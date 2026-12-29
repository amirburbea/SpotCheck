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
    IWorkoutRepository? workouts = null,
    ILogger<SessionHub>? logger = null)
{
    private readonly ConcurrentDictionary<Guid, ManagedUserSession> _sessions = new();
    private readonly ConcurrentDictionary<Guid, WorkoutSaveQueue> _saveQueues = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _accountRemovals = new();

    /// <summary>How long a disconnected workout stays resumable; matches when the sweeper closes its database row.</summary>
    public TimeSpan IdleThreshold { get; init; } = StaleSessionSweeper.IdleThreshold;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    public int ActiveUserCount => this._sessions.Count;

    public ManagedUserSession GetOrCreate(Guid accountId) =>
        this._sessions.GetOrAdd(accountId, id =>
        {
            WorkoutSaveQueue saves = this.SavesFor(id);
            saves.ResetFailures();
            return new ManagedUserSession(id, catalog, llm, saves, workouts, logger, this.Clock);
        });

    /// <summary>The account's save queue. It outlives each workout, so a finished one can still be written.</summary>
    public WorkoutSaveQueue SavesFor(Guid accountId) =>
        this._saveQueues.GetOrAdd(accountId, _ => new WorkoutSaveQueue(logger) { FirstRetryDelay = this.FirstRetryDelay });

    /// <summary>
    /// Resumes the account's workout after a brief disconnect, or starts a fresh one when the previous
    /// workout ended, sat idle too long, or was already closed in the database.
    /// </summary>
    public async Task<ManagedUserSession> ResumeOrCreateAsync(Guid accountId, CancellationToken ct = default)
    {
        ManagedUserSession session = this.GetOrCreate(accountId);
        if (await session.CanResumeAsync(this.IdleThreshold, ct).ConfigureAwait(false))
        {
            return session;
        }
        this._sessions.TryRemove(KeyValuePair.Create(accountId, session));
        return this.GetOrCreate(accountId);
    }

    public void Remove(Guid accountId) => this._sessions.TryRemove(accountId, out _);

    /// <summary>Cancelled when the account is deleted. Take it before checking enrollment, so a deletion in between is not missed.</summary>
    public CancellationToken AccountRemoved(Guid accountId) =>
        this._accountRemovals.GetOrAdd(accountId, _ => new CancellationTokenSource()).Token;

    /// <summary>Disconnects a deleted account's phones and forgets its live workout.</summary>
    public void RemoveAccount(Guid accountId)
    {
        this.Remove(accountId);
        this._saveQueues.TryRemove(accountId, out _);
        if (this._accountRemovals.TryRemove(accountId, out CancellationTokenSource? removal))
        {
            removal.Cancel();
        }
    }
}

public sealed class ManagedUserSession(
    Guid accountId,
    ExerciseCatalog catalog,
    ICoachLlmClient llm,
    WorkoutSaveQueue saves,
    IWorkoutRepository? workouts = null,
    ILogger? logger = null,
    TimeProvider? clock = null)
{
    /// <summary>A camera silent for longer than this (Bluetooth drop, dead battery) loses its say in camera selection.</summary>
    private static readonly TimeSpan CameraSilenceLimit = TimeSpan.FromSeconds(1);

    /// <summary>How long a reply waits for its save; after this the save carries on in the background.</summary>
    private static readonly TimeSpan SaveGrace = TimeSpan.FromSeconds(2);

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
    private readonly Dictionary<byte, long> _lastFrameAt = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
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
    private bool _dbOpenRequested;
    private bool _dbSessionOpened;
    private bool _ended;
    private uint _nextCueId;

    public Guid SessionId { get; } = Guid.NewGuid();
    public WorkoutSessionContext Context { get; } = new(accountId);

    public bool IsEnded
    {
        get
        {
            lock (this._gate)
            {
                return this._ended;
            }
        }
    }

    public async Task<bool> CanResumeAsync(TimeSpan idleThreshold, CancellationToken ct = default)
    {
        lock (this._gate)
        {
            if (this._ended || DateTimeOffset.UtcNow - this.Context.LastHeartbeatAt > idleThreshold)
            {
                return false;
            }
        }
        return await this.HeartbeatAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks the workout as still in progress so warm-ups and long rests are not swept as abandoned.
    /// Returns false only when the database has already closed the session.
    /// </summary>
    public async Task<bool> HeartbeatAsync(CancellationToken ct = default)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (this._gate)
        {
            if (this._ended)
            {
                return false;
            }
            this.Context.LastHeartbeatAt = now;
            if (!this._dbSessionOpened || workouts is null)
            {
                return true;
            }
        }
        try
        {
            return await workouts.TouchSessionHeartbeatAsync(accountId, this.Context.StartedAt, now, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Failed to refresh workout_session heartbeat for {AccountId}.", accountId);
            return true;
        }
    }

    public async Task<RegisterSessionResponse> RegisterSessionAsync(RegisterSessionRequest req, CancellationToken ct = default)
    {
        lock (this._gate)
        {
            if (req.HasGymId && Guid.TryParse(req.GymId, out Guid parsedGym))
            {
                this.Context.GymId = parsedGym;
            }
            this._targetDurationMin = req.HasTargetDurationMin
                ? (req.TargetDurationMin > 0 ? req.TargetDurationMin : null)
                : 60;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (CameraInfo cam in req.Cameras)
            {
                byte slot = (byte)cam.CameraSlot;
                this.Context.Cameras[slot] = new CameraSensorState(
                    slot,
                    cam.DeviceId,
                    MapAngleHint(cam.AngleHint),
                    LastFrameSeq: 0,
                    LastTargetScore: 0f,
                    LastSeenAt: now);
            }
        }
        await WaitBrieflyAsync(this.EnsureDbSessionOpen(), ct).ConfigureAwait(false);
        return new RegisterSessionResponse
        {
            CorrelationId = req.CorrelationId,
            SessionId = this.SessionId.ToString("D"),
            SessionStartEpochMs = this.Context.StartedAt.ToUnixTimeMilliseconds(),
        };
    }

    public (StartSetResponse? Response, ErrorResponse? Error, IReadOnlyList<SensorControl> SensorControls)
        StartSet(StartSetRequest req)
    {
        lock (this._gate)
        {
            if (this._ended)
            {
                return (null, new ErrorResponse
                {
                    CorrelationId = req.CorrelationId,
                    Message = "This workout has ended. Register a new session before starting a set.",
                }, []);
            }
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
            if (setStart < this.Context.StartedAt)
            {
                setStart = this.Context.StartedAt.AddMilliseconds(1);
            }
            this._activeExercise = exercise;
            this._activeRequiredJoints = exercise.RequiredJoints
                .Select(PoseLandmarks.GetIndex)
                .ToArray();
            this._repStateMachine = new RepStateMachine(exercise);
            this._activeSetStartedAt = setStart;
            this._activeWeightKg = req.HasWeightKg ? (decimal)req.WeightKg : null;
            this._activeTargetReps = req.HasTargetReps ? req.TargetReps : null;
            this._activeSetMaxCameras = Math.Max(1, this.Context.Cameras.Count);
            this._completedRepsInCurrentSet.Clear();
            this.Context.ActiveExerciseId = exercise.Id;
            this.Context.CompletedRepsInSet = 0;
            StartSetResponse resp = new()
            {
                CorrelationId = req.CorrelationId,
                ExerciseId = exercise.Id,
            };
            resp.RequiredJoints.AddRange(exercise.RequiredJoints);
            List<SensorControl> controls = this.BuildSensorControls(SensorMode.Active, targetFps: 20);
            return (resp, null, controls);
        }
    }

    public async Task<(AckResponse Response, IReadOnlyList<SensorControl> SensorControls, CoachCue? DebriefCue)>
        EndSetAsync(EndSetRequest req, CancellationToken ct = default)
    {
        CompletedSetPayload? commitPayload = null;
        CoachDebriefRequest? debriefRequest = null;
        IReadOnlyList<SensorControl> controls;
        lock (this._gate)
        {
            DateTimeOffset setEnd = req.HasClientTimestampMs && req.ClientTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(req.ClientTimestampMs)
                : DateTimeOffset.UtcNow;
            if (this._activeExercise is not null && this._activeSetStartedAt is not null)
            {
                DateTimeOffset setStart = this._activeSetStartedAt.Value;
                if (setEnd <= setStart)
                {
                    setEnd = setStart.AddSeconds(1);
                }
                CompletedRepPayload[] repsCopy = [.. this._completedRepsInCurrentSet];
                bool highFatigue = DetectHighFatigue(repsCopy);
                string[] allFlags = repsCopy
                    .SelectMany(r => JsonSerializer.Deserialize<string[]>(r.FormFlagsJson) ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                int? actualRestSec = this._lastSetEndedAt is not null
                    ? Math.Max(0, (int)(setStart - this._lastSetEndedAt.Value).TotalSeconds)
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
                    SessionStart: this.Context.StartedAt,
                    SetStart: setStart,
                    SetEnd: setEnd,
                    ExerciseId: this._activeExercise.Id,
                    WeightKg: this._activeWeightKg,
                    TargetReps: this._activeTargetReps,
                    Rpe: req.HasRpe ? (decimal)req.Rpe : null,
                    CameraCount: this._activeSetMaxCameras,
                    MetricsSummaryJson: summaryJson,
                    Reps: repsCopy);
                int? remainingMin = this._targetDurationMin is not null
                    ? Math.Max(0, this._targetDurationMin.Value - (int)(setEnd - this.Context.StartedAt).TotalMinutes)
                    : null;
                debriefRequest = new CoachDebriefRequest(
                    ExerciseId: this._activeExercise.Id,
                    WeightKg: this._activeWeightKg,
                    TargetReps: this._activeTargetReps,
                    Rpe: req.HasRpe ? (decimal)req.Rpe : null,
                    CompletedReps: repsCopy.Length,
                    ActualRestSec: actualRestSec,
                    HighFatigue: highFatigue,
                    FormFlags: allFlags,
                    RemainingSessionMinutes: remainingMin);
                this._lastSetEndedAt = setEnd;
            }
            this._activeExercise = null;
            this._activeRequiredJoints = DefaultRequiredJoints;
            this._repStateMachine = null;
            this._activeSetStartedAt = null;
            this._completedRepsInCurrentSet.Clear();
            this.Context.ActiveExerciseId = null;
            controls = this.BuildSensorControls(SensorMode.Idle, targetFps: 1);
        }
        if (commitPayload is not null && workouts is not null)
        {
            _ = this.EnsureDbSessionOpen();
            Task saved = saves.EnqueueAsync("save a completed set", token => workouts.CommitCompletedSetAsync(commitPayload, token), commitPayload);
            await WaitBrieflyAsync(saved, ct).ConfigureAwait(false);
        }
        CoachCue? debriefCue = null;
        if (debriefRequest is not null && llm.IsEnabled)
        {
            CoachDebriefResponse? debrief = await llm.GenerateSetDebriefAsync(debriefRequest, ct).ConfigureAwait(false);
            if (debrief is not null && !string.IsNullOrWhiteSpace(debrief.Text))
            {
                uint cueId;
                lock (this._gate)
                {
                    cueId = ++this._nextCueId;
                }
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

    public async Task<(AckResponse Response, IReadOnlyList<SensorControl> SensorControls)>
        EndSessionAsync(EndSessionRequest req, CancellationToken ct = default)
    {
        bool shouldCloseDb;
        DateTimeOffset endedAt;
        IReadOnlyList<SensorControl> controls;
        lock (this._gate)
        {
            endedAt = req.HasClientTimestampMs && req.ClientTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(req.ClientTimestampMs)
                : DateTimeOffset.UtcNow;
            if (endedAt <= this.Context.StartedAt)
            {
                endedAt = this.Context.StartedAt.AddSeconds(1);
            }
            this._ended = true;
            shouldCloseDb = this._dbOpenRequested;
            this._dbSessionOpened = false;
            this._activeExercise = null;
            this._repStateMachine = null;
            this._activeSetStartedAt = null;
            this._completedRepsInCurrentSet.Clear();
            this.Context.ActiveExerciseId = null;
            controls = this.BuildSensorControls(SensorMode.Idle, targetFps: 1);
        }
        if (shouldCloseDb && workouts is not null)
        {
            string summaryJson = JsonSerializer.Serialize(new
            {
                closedExplicitly = true,
                endedAtUtc = endedAt,
            });
            Task closed = saves.EnqueueAsync("complete a workout", token =>
                workouts.CompleteSessionAsync(accountId, this.Context.StartedAt, endedAt, summaryJson, token));
            await WaitBrieflyAsync(closed, ct).ConfigureAwait(false);
        }
        return (new AckResponse { CorrelationId = req.CorrelationId }, controls);
    }

    private Task EnsureDbSessionOpen()
    {
        Guid? gymId;
        lock (this._gate)
        {
            if (workouts is null || this._dbOpenRequested)
            {
                return Task.CompletedTask;
            }
            this._dbOpenRequested = true;
            gymId = this.Context.GymId;
        }
        return saves.EnqueueAsync("open a workout", async token =>
        {
            await workouts.OpenSessionAsync(accountId, this.Context.StartedAt, gymId, token).ConfigureAwait(false);
            lock (this._gate)
            {
                this._dbSessionOpened = !this._ended;
            }
        });
    }

    private static Task WaitBrieflyAsync(Task save, CancellationToken ct) =>
        Task.WhenAny(save, Task.Delay(SaveGrace, ct));

    public async Task<CoachCue?> HandleVoiceQueryAsync(VoiceQueryRequest req, CancellationToken ct = default)
    {
        if (!llm.IsEnabled || string.IsNullOrWhiteSpace(req.Transcript))
        {
            return null;
        }
        string ctxJson;
        lock (this._gate)
        {
            ctxJson = JsonSerializer.Serialize(new
            {
                activeExercise = this.Context.ActiveExerciseId,
                completedRepsInSet = this.Context.CompletedRepsInSet,
                cameraCount = this.Context.Cameras.Count,
                elapsedMinutes = (int)(DateTimeOffset.UtcNow - this.Context.StartedAt).TotalMinutes,
            });
        }
        string? answer = await llm.AnswerVoiceQueryAsync(req.Transcript, ctxJson, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }
        uint cueId;
        lock (this._gate)
        {
            cueId = ++this._nextCueId;
        }
        return new CoachCue
        {
            CueId = cueId,
            RuleId = "voice_reply",
            Text = answer.Trim(),
            Severity = CueSeverity.Info,
            AudioFocus = AudioFocusMode.Pause,
            RepCount = this.Context.CompletedRepsInSet,
            HasAudioStream = false,
        };
    }

    public IReadOnlyList<CoachCue> IngestPoseFrame(PoseFrame frame)
    {
        lock (this._gate)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            this.Context.LastHeartbeatAt = now;
            string existingDevice = "unknown";
            CameraAngle angleHint = CameraAngle.Any;
            if (this.Context.Cameras.TryGetValue(frame.CameraSlot, out CameraSensorState? prev))
            {
                existingDevice = prev.DeviceId;
                angleHint = prev.AngleHint;
            }
            this.Context.Cameras[frame.CameraSlot] = new CameraSensorState(
                frame.CameraSlot,
                existingDevice,
                angleHint,
                frame.FrameSeq,
                frame.TargetScore,
                now);
            this._activeSetMaxCameras = Math.Max(this._activeSetMaxCameras, this.Context.Cameras.Count);
            float score = this._fusion.ScoreFrame(frame, this._activeRequiredJoints);
            this._scores[frame.CameraSlot] = score;
            this._lastFrameAt[frame.CameraSlot] = this._clock.GetTimestamp();
            this.DropSilentCameras();
            CameraSelectionResult selection = this._fusion.SelectActiveCamera(this._scores);
            if (this._activeExercise is null ||
                this._repStateMachine is null ||
                frame.WorldLandmarks is null ||
                !this._fusion.IsUsable(score))
            {
                return [];
            }
            // Every usable camera informs the form rules for its angle; only the active one counts reps.
            Dictionary<string, float> metrics = ExerciseMetricEvaluator.Evaluate(this._activeExercise, frame.WorldLandmarks);
            this._repStateMachine.ObserveView(frame.TsDeltaMs, metrics, angleHint);
            if (selection.ActiveCameraSlot != frame.CameraSlot)
            {
                return [];
            }
            RepStepResult step = this._repStateMachine.Update(frame.TsDeltaMs, metrics, angleHint);
            this.Context.CompletedRepsInSet = step.CompletedRepCount;
            if (step.CompletedRep is not null && this._activeSetStartedAt is not null)
            {
                RepCompletedEvent rep = step.CompletedRep;
                int totalRepMs = Math.Max(100, rep.EccentricMs + rep.ConcentricMs);
                DateTimeOffset repEnd = this.Context.StartedAt.AddMilliseconds(Math.Max(1, frame.TsDeltaMs));
                DateTimeOffset repStart = repEnd.AddMilliseconds(-totalRepMs);
                // Ensure strictly contained inside [setStart, ...) and non-overlapping with previous rep.
                if (repStart < this._activeSetStartedAt.Value)
                {
                    repStart = this._activeSetStartedAt.Value;
                }
                if (this._completedRepsInCurrentSet.Count > 0 && repStart < this._completedRepsInCurrentSet[^1].RepEnd)
                {
                    repStart = this._completedRepsInCurrentSet[^1].RepEnd;
                }
                if (repEnd <= repStart)
                {
                    repEnd = repStart.AddMilliseconds(100);
                }
                this._completedRepsInCurrentSet.Add(new CompletedRepPayload(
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
            if (step.Cues.Count == 0 && step.CompletedRep is null)
            {
                return [];
            }
            List<CoachCue> outbound = [with(Math.Max(1, step.Cues.Count))];
            foreach (TriggeredCue cue in step.Cues)
            {
                CoachCue proto = new()
                {
                    CueId = ++this._nextCueId,
                    RuleId = cue.RuleId,
                    Text = cue.CueText,
                    Severity = MapSeverity(cue.Severity),
                    AudioFocus = MapAudioFocus(cue.AudioFocus),
                    RepCount = step.CompletedRepCount,
                    HasAudioStream = false,
                    FrameTsDeltaMs = frame.TsDeltaMs,
                };
                foreach (string joint in cue.HighlightJoints)
                {
                    if (PoseLandmarks.TryGetIndex(joint, out int idx))
                    {
                        proto.HighlightJointIndices.Add(idx);
                    }
                }
                outbound.Add(proto);
            }
            // Emit a silent rep-count update on clean reps so the phone's live counter always increments.
            if (step.CompletedRep is not null && outbound.Count == 0)
            {
                outbound.Add(new CoachCue
                {
                    CueId = ++this._nextCueId,
                    RuleId = "rep_completed",
                    Text = string.Empty,
                    Severity = CueSeverity.Info,
                    AudioFocus = AudioFocusMode.None,
                    RepCount = step.CompletedRepCount,
                    HasAudioStream = false,
                    FrameTsDeltaMs = frame.TsDeltaMs,
                });
            }
            return outbound;
        }
    }

    private static bool DetectHighFatigue(IReadOnlyList<CompletedRepPayload> reps)
    {
        if (reps.Count < 3)
        {
            return false;
        }
        int? firstConcentric = reps[0].ConcentricMs;
        int? lastConcentric = reps[^1].ConcentricMs;
        return firstConcentric is > 0 && lastConcentric is not null && lastConcentric.Value >= firstConcentric.Value * 1.6;
    }

    private List<SensorControl> BuildSensorControls(SensorMode mode, int targetFps)
    {
        List<SensorControl> list = [];
        foreach (byte slot in this.Context.Cameras.Keys)
        {
            if (slot == 0)
            {
                continue;
            }
            list.Add(new SensorControl
            {
                CameraSlot = slot,
                Mode = mode,
                TargetFps = targetFps,
            });
        }
        return list;
    }

    private void DropSilentCameras()
    {
        foreach ((byte slot, long lastFrameAt) in this._lastFrameAt)
        {
            if (this._clock.GetElapsedTime(lastFrameAt) > CameraSilenceLimit)
            {
                this._scores.Remove(slot);
            }
        }
    }

    private static CameraAngle MapAngleHint(CameraAngleHint hint) => hint switch
    {
        CameraAngleHint.Front => CameraAngle.Front,
        CameraAngleHint.Left or CameraAngleHint.Right => CameraAngle.Side,
        CameraAngleHint.Back => CameraAngle.Back,
        _ => CameraAngle.Any,
    };

    private static CueSeverity MapSeverity(RuleSeverity s) => s switch
    {
        RuleSeverity.Info => CueSeverity.Info,
        RuleSeverity.Stop => CueSeverity.Stop,
        _ => CueSeverity.Warn,
    };

    private static AudioFocusMode MapAudioFocus(RuleAudioFocus focus) => focus switch
    {
        RuleAudioFocus.None => AudioFocusMode.None,
        RuleAudioFocus.Pause => AudioFocusMode.Pause,
        _ => AudioFocusMode.Duck,
    };
}
