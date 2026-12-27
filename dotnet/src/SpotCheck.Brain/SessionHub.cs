using System.Collections.Concurrent;
using System.Text.Json;
using SpotCheck.Core;
using SpotCheck.Core.Abstractions;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Brain;

/// <summary>
/// Thread-safe multi-user hub keeping each lifter's session, cameras, persistence, and rep state machine isolated.
/// </summary>
public sealed class SessionHub(
    ExerciseCatalog catalog,
    ICoachLlmClient llm,
    IAccountRepository? accounts = null,
    IWorkoutRepository? workouts = null,
    ILogger<SessionHub>? logger = null)
{
    private readonly ConcurrentDictionary<Guid, ManagedUserSession> _sessions = new();

    public int ActiveUserCount => _sessions.Count;

    public ManagedUserSession GetOrCreate(Guid accountId) =>
        _sessions.GetOrAdd(accountId, id => new ManagedUserSession(id, catalog, llm, accounts, workouts, logger));

    public void Remove(Guid accountId) => _sessions.TryRemove(accountId, out _);
}

public sealed class ManagedUserSession(
    Guid accountId,
    ExerciseCatalog catalog,
    ICoachLlmClient llm,
    IAccountRepository? accounts = null,
    IWorkoutRepository? workouts = null,
    ILogger? logger = null)
{
    private static readonly int[] DefaultRequiredJoints =
    [
        PoseLandmarks.LeftShoulder,
        PoseLandmarks.RightShoulder,
        PoseLandmarks.LeftHip,
        PoseLandmarks.RightHip,
        PoseLandmarks.LeftKnee,
        PoseLandmarks.RightKnee,
        PoseLandmarks.LeftAnkle,
        PoseLandmarks.RightAnkle,
    ];

    private readonly Lock _gate = new();
    private readonly CameraFusion _fusion = new();
    private readonly Dictionary<byte, float> _scores = [];
    private readonly List<CompletedRepPayload> _completedRepsInCurrentSet = [];

    private ExerciseDefinition? _activeExercise;
    private int[] _activeRequiredJoints = DefaultRequiredJoints;
    private RepStateMachine? _repStateMachine;
    private DateTimeOffset? _activeSetStartedAt;
    private DateTimeOffset? _lastSetEndedAt;
    private decimal? _activeWeightKg;
    private int? _activeTargetReps;
    private int _activeSetMaxCameras = 1;
    private int? _targetDurationMin = 60;
    private bool _dbSessionOpened;
    private uint _nextCueId;

    public Guid SessionId { get; } = Guid.NewGuid();
    public WorkoutSessionContext Context { get; } = new(accountId);

    public async Task<RegisterSessionResponse> RegisterSessionAsync(RegisterSessionRequest req, CancellationToken ct = default)
    {
        bool shouldOpenDbSession;
        Guid? gymId;

        lock (_gate)
        {
            if (req.HasGymId && Guid.TryParse(req.GymId, out Guid parsedGym))
                Context.GymId = parsedGym;

            _targetDurationMin = req.HasTargetDurationMin
                ? (req.TargetDurationMin > 0 ? req.TargetDurationMin : null)
                : 60;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (CameraInfo cam in req.Cameras)
            {
                byte slot = (byte)cam.CameraSlot;
                Context.Cameras[slot] = new CameraSensorState(
                    slot,
                    cam.DeviceId,
                    MapAngleHint(cam.AngleHint),
                    LastFrameSeq: 0,
                    LastTargetScore: 0f,
                    LastSeenAt: now);
            }

            shouldOpenDbSession = !_dbSessionOpened;
            gymId = Context.GymId;
        }

        if (shouldOpenDbSession && accounts is not null && workouts is not null)
        {
            try
            {
                await accounts.EnsureAccountAsync(accountId, $"dev:{accountId:D}", null, ct);
                await workouts.OpenSessionAsync(accountId, Context.StartedAt, gymId, ct);
                lock (_gate) _dbSessionOpened = true;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to open workout_session in Postgres for {AccountId}; continuing in-memory.", accountId);
            }
        }

        return new RegisterSessionResponse
        {
            CorrelationId = req.CorrelationId,
            SessionId = SessionId.ToString("D"),
            SessionStartEpochMs = Context.StartedAt.ToUnixTimeMilliseconds(),
        };
    }

    public (StartSetResponse? Response, ErrorResponse? Error, IReadOnlyList<SensorControl> SensorControls)
        StartSet(StartSetRequest req)
    {
        lock (_gate)
        {
            if (!catalog.TryGet(req.ExerciseId, out ExerciseDefinition exercise))
            {
                return (null, new ErrorResponse
                {
                    CorrelationId = req.CorrelationId,
                    Message = $"Unknown exercise_id '{req.ExerciseId}'.",
                }, []);
            }

            DateTimeOffset setStart = req.HasClientTimestampMs && req.ClientTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(req.ClientTimestampMs)
                : DateTimeOffset.UtcNow;
            if (setStart < Context.StartedAt)
                setStart = Context.StartedAt.AddMilliseconds(1);

            _activeExercise = exercise;
            _activeRequiredJoints = exercise.RequiredJoints
                .Select(PoseLandmarks.GetIndex)
                .ToArray();
            _repStateMachine = new RepStateMachine(exercise);
            _activeSetStartedAt = setStart;
            _activeWeightKg = req.HasWeightKg ? (decimal)req.WeightKg : null;
            _activeTargetReps = req.HasTargetReps ? req.TargetReps : null;
            _activeSetMaxCameras = Math.Max(1, Context.Cameras.Count);
            _completedRepsInCurrentSet.Clear();

            Context.ActiveExerciseId = exercise.Id;
            Context.CompletedRepsInSet = 0;

            var resp = new StartSetResponse
            {
                CorrelationId = req.CorrelationId,
                ExerciseId = exercise.Id,
            };
            resp.RequiredJoints.AddRange(exercise.RequiredJoints);

            var controls = BuildSensorControls(SensorMode.Active, targetFps: 20);
            return (resp, null, controls);
        }
    }

    public async Task<(AckResponse Response, IReadOnlyList<SensorControl> SensorControls, CoachCue? DebriefCue)>
        EndSetAsync(EndSetRequest req, CancellationToken ct = default)
    {
        CompletedSetPayload? commitPayload = null;
        CoachDebriefRequest? debriefRequest = null;
        IReadOnlyList<SensorControl> controls;

        lock (_gate)
        {
            DateTimeOffset setEnd = req.HasClientTimestampMs && req.ClientTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(req.ClientTimestampMs)
                : DateTimeOffset.UtcNow;

            if (_activeExercise is not null && _activeSetStartedAt is not null)
            {
                DateTimeOffset setStart = _activeSetStartedAt.Value;
                if (setEnd <= setStart)
                    setEnd = setStart.AddSeconds(1);

                var repsCopy = _completedRepsInCurrentSet.ToArray();
                bool highFatigue = DetectHighFatigue(repsCopy);
                string[] allFlags = repsCopy
                    .SelectMany(r => JsonSerializer.Deserialize<string[]>(r.FormFlagsJson) ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                int? actualRestSec = _lastSetEndedAt is not null
                    ? Math.Max(0, (int)(setStart - _lastSetEndedAt.Value).TotalSeconds)
                    : null;

                string summaryJson = JsonSerializer.Serialize(new
                {
                    completedReps = repsCopy.Length,
                    highFatigue,
                    actualRestSec,
                    formFlags = allFlags,
                });

                commitPayload = new CompletedSetPayload(
                    AccountId: accountId,
                    SessionStart: Context.StartedAt,
                    SetStart: setStart,
                    SetEnd: setEnd,
                    ExerciseId: _activeExercise.Id,
                    WeightKg: _activeWeightKg,
                    TargetReps: _activeTargetReps,
                    Rpe: req.HasRpe ? (decimal)req.Rpe : null,
                    CameraCount: _activeSetMaxCameras,
                    MetricsSummaryJson: summaryJson,
                    Reps: repsCopy);

                int? remainingMin = _targetDurationMin is not null
                    ? Math.Max(0, _targetDurationMin.Value - (int)(setEnd - Context.StartedAt).TotalMinutes)
                    : null;
                debriefRequest = new CoachDebriefRequest(
                    ExerciseId: _activeExercise.Id,
                    WeightKg: _activeWeightKg,
                    TargetReps: _activeTargetReps,
                    Rpe: req.HasRpe ? (decimal)req.Rpe : null,
                    CompletedReps: repsCopy.Length,
                    ActualRestSec: actualRestSec,
                    HighFatigue: highFatigue,
                    FormFlags: allFlags,
                    RemainingSessionMinutes: remainingMin);

                _lastSetEndedAt = setEnd;
            }

            _activeExercise = null;
            _activeRequiredJoints = DefaultRequiredJoints;
            _repStateMachine = null;
            _activeSetStartedAt = null;
            _completedRepsInCurrentSet.Clear();
            Context.ActiveExerciseId = null;

            controls = BuildSensorControls(SensorMode.Idle, targetFps: 1);
        }

        if (commitPayload is not null && workouts is not null)
        {
            try
            {
                if (!_dbSessionOpened && accounts is not null)
                {
                    await accounts.EnsureAccountAsync(accountId, $"dev:{accountId:D}", null, ct);
                    await workouts.OpenSessionAsync(accountId, Context.StartedAt, Context.GymId, ct);
                    lock (_gate) _dbSessionOpened = true;
                }

                await workouts.CommitCompletedSetAsync(commitPayload, ct);
                await workouts.TouchSessionHeartbeatAsync(accountId, Context.StartedAt, DateTimeOffset.UtcNow, ct);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to commit completed set for {AccountId}.", accountId);
            }
        }

        CoachCue? debriefCue = null;
        if (debriefRequest is not null && llm.IsEnabled)
        {
            CoachDebriefResponse? debrief = await llm.GenerateSetDebriefAsync(debriefRequest, ct);
            if (debrief is not null && !string.IsNullOrWhiteSpace(debrief.Text))
            {
                uint cueId;
                lock (_gate) cueId = ++_nextCueId;
                debriefCue = new CoachCue
                {
                    CueId = cueId,
                    RuleId = "set_debrief",
                    Text = debrief.Text,
                    Severity = CueSeverity.Info,
                    AudioFocus = AudioFocusMode.Pause,
                    RepCount = debriefRequest.CompletedReps,
                    HasAudioStream = false,
                };
            }
        }

        return (new AckResponse { CorrelationId = req.CorrelationId }, controls, debriefCue);
    }

    public async Task<CoachCue?> HandleVoiceQueryAsync(VoiceQueryRequest req, CancellationToken ct = default)
    {
        if (!llm.IsEnabled || string.IsNullOrWhiteSpace(req.Transcript))
            return null;

        string ctxJson;
        lock (_gate)
        {
            ctxJson = JsonSerializer.Serialize(new
            {
                activeExercise = Context.ActiveExerciseId,
                completedRepsInSet = Context.CompletedRepsInSet,
                cameraCount = Context.Cameras.Count,
                elapsedMinutes = (int)(DateTimeOffset.UtcNow - Context.StartedAt).TotalMinutes,
            });
        }

        string? answer = await llm.AnswerVoiceQueryAsync(req.Transcript, ctxJson, ct);
        if (string.IsNullOrWhiteSpace(answer))
            return null;

        uint cueId;
        lock (_gate) cueId = ++_nextCueId;
        return new CoachCue
        {
            CueId = cueId,
            RuleId = "voice_reply",
            Text = answer.Trim(),
            Severity = CueSeverity.Info,
            AudioFocus = AudioFocusMode.Pause,
            RepCount = Context.CompletedRepsInSet,
            HasAudioStream = false,
        };
    }

    public IReadOnlyList<CoachCue> IngestPoseFrame(PoseFrame frame)
    {
        lock (_gate)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            Context.LastHeartbeatAt = now;

            string existingDevice = "unknown";
            string angleHint = "auto";
            if (Context.Cameras.TryGetValue(frame.CameraSlot, out CameraSensorState? prev))
            {
                existingDevice = prev.DeviceId;
                angleHint = prev.AngleHint;
            }

            Context.Cameras[frame.CameraSlot] = new CameraSensorState(
                frame.CameraSlot,
                existingDevice,
                angleHint,
                frame.FrameSeq,
                frame.TargetScore,
                now);
            _activeSetMaxCameras = Math.Max(_activeSetMaxCameras, Context.Cameras.Count);

            float score = _fusion.ScoreFrame(frame, _activeRequiredJoints);
            _scores[frame.CameraSlot] = score;
            CameraSelectionResult selection = _fusion.SelectActiveCamera(_scores);

            if (_activeExercise is null ||
                _repStateMachine is null ||
                frame.WorldLandmarks is null ||
                selection.ActiveCameraSlot != frame.CameraSlot)
            {
                return [];
            }

            Dictionary<string, float> metrics = ExerciseMetricEvaluator.Evaluate(_activeExercise, frame.WorldLandmarks);
            RepStepResult step = _repStateMachine.Update(frame.TsDeltaMs, metrics, angleHint);
            Context.CompletedRepsInSet = step.CompletedRepCount;

            if (step.CompletedRep is not null && _activeSetStartedAt is not null)
            {
                RepCompletedEvent rep = step.CompletedRep;
                int totalRepMs = Math.Max(100, rep.EccentricMs + rep.ConcentricMs);
                DateTimeOffset repEnd = Context.StartedAt.AddMilliseconds(Math.Max(1, frame.TsDeltaMs));
                DateTimeOffset repStart = repEnd.AddMilliseconds(-totalRepMs);

                // Ensure strictly contained inside [setStart, ...) and non-overlapping with previous rep.
                if (repStart < _activeSetStartedAt.Value)
                    repStart = _activeSetStartedAt.Value;
                if (_completedRepsInCurrentSet.Count > 0 && repStart < _completedRepsInCurrentSet[^1].RepEnd)
                    repStart = _completedRepsInCurrentSet[^1].RepEnd;
                if (repEnd <= repStart)
                    repEnd = repStart.AddMilliseconds(100);

                _completedRepsInCurrentSet.Add(new CompletedRepPayload(
                    RepStart: repStart,
                    RepEnd: repEnd,
                    RepNumber: rep.RepNumber,
                    EccentricMs: rep.EccentricMs,
                    ConcentricMs: rep.ConcentricMs,
                    MinAngle: (decimal)MathF.Round(rep.MinAngle, 2),
                    MaxAngle: (decimal)MathF.Round(rep.MaxAngle, 2),
                    AvgConfidence: (decimal)MathF.Round(selection.ActiveConfidence, 3),
                    FormFlagsJson: JsonSerializer.Serialize(rep.FormFlags)));
            }

            if (step.Cues.Count == 0)
                return [];

            var outbound = new List<CoachCue>(step.Cues.Count);
            foreach (TriggeredCue cue in step.Cues)
            {
                var proto = new CoachCue
                {
                    CueId = ++_nextCueId,
                    RuleId = cue.RuleId,
                    Text = cue.CueText,
                    Severity = MapSeverity(cue.Severity),
                    AudioFocus = MapAudioFocus(cue.AudioFocus),
                    RepCount = cue.RepCount,
                    HasAudioStream = false,
                    FrameTsDeltaMs = frame.TsDeltaMs,
                };

                foreach (string joint in cue.HighlightJoints)
                {
                    if (PoseLandmarks.TryGetIndex(joint, out int idx))
                        proto.HighlightJointIndices.Add(idx);
                }

                outbound.Add(proto);
            }

            return outbound;
        }
    }

    private static bool DetectHighFatigue(IReadOnlyList<CompletedRepPayload> reps)
    {
        if (reps.Count < 3)
            return false;

        int? firstConcentric = reps[0].ConcentricMs;
        int? lastConcentric = reps[^1].ConcentricMs;
        return firstConcentric is > 0 && lastConcentric is not null && lastConcentric.Value >= firstConcentric.Value * 1.6;
    }

    private List<SensorControl> BuildSensorControls(SensorMode mode, int targetFps)
    {
        var list = new List<SensorControl>();
        foreach (byte slot in Context.Cameras.Keys)
        {
            if (slot == 0)
                continue;

            list.Add(new SensorControl
            {
                CameraSlot = slot,
                Mode = mode,
                TargetFps = targetFps,
            });
        }
        return list;
    }

    private static string MapAngleHint(CameraAngleHint hint) => hint switch
    {
        CameraAngleHint.Front => "front",
        CameraAngleHint.Left or CameraAngleHint.Right => "side",
        CameraAngleHint.Back => "back",
        _ => "any",
    };

    private static CueSeverity MapSeverity(string s) => s.ToLowerInvariant() switch
    {
        "info" => CueSeverity.Info,
        "stop" => CueSeverity.Stop,
        _ => CueSeverity.Warn,
    };

    private static AudioFocusMode MapAudioFocus(string s) => s.ToLowerInvariant() switch
    {
        "none" => AudioFocusMode.None,
        "pause" => AudioFocusMode.Pause,
        _ => AudioFocusMode.Duck,
    };
}
