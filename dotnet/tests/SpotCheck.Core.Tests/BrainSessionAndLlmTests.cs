using System.Net;
using System.Numerics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SpotCheck.Brain;
using SpotCheck.Core;
using SpotCheck.Core.Abstractions;
using SpotCheck.Data;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class BrainSessionAndLlmTests
{
    private const string ConnStr = "Host=localhost;Port=5432;Database=spotcheck;Username=spotcheck;Password=changeme";

    private sealed class StubHttpHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
    }

    private sealed class FakeCoachLlm : ICoachLlmClient
    {
        public bool IsEnabled => true;

        public async Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default) =>
            new($"Solid {request.CompletedReps} reps on {request.ExerciseId}. Take 2 minutes.");

        public async Task<string?> AnswerVoiceQueryAsync(string transcript, string sessionContextJson, CancellationToken ct = default) =>
            "Try a goblet squat if the rack is taken.";
    }

    private static string FindExercisesDir()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "exercises");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate exercises directory.");
    }

    private static PoseFrame BuildSquatPoseFrame(int tsDeltaMs, float kneeAngleDeg)
    {
        ImageLandmark[] img = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(_ => new ImageLandmark(0.5f, 0.5f, 0.95f))
            .ToArray();

        float rad = kneeAngleDeg * (MathF.PI / 180f);
        // Hip above knee (0, -0.5, 0); ankle rotated by kneeAngleDeg from hip vector
        Vector3 hipL = new(-0.15f, -0.5f, 0f);
        Vector3 hipR = new(0.15f, -0.5f, 0f);
        Vector3 kneeL = new(-0.15f, 0f, 0f);
        Vector3 kneeR = new(0.15f, 0f, 0f);
        Vector3 ankleOffset = new(0f, -0.5f * MathF.Cos(rad), 0.5f * MathF.Sin(rad));

        Vector3[] world = new Vector3[PoseFrame.LandmarkCount];
        world[PoseLandmarks.LeftShoulder] = new Vector3(-0.15f, -1.0f, 0f);
        world[PoseLandmarks.RightShoulder] = new Vector3(0.15f, -1.0f, 0f);
        world[PoseLandmarks.LeftHip] = hipL;
        world[PoseLandmarks.RightHip] = hipR;
        world[PoseLandmarks.LeftKnee] = kneeL;
        world[PoseLandmarks.RightKnee] = kneeR;
        world[PoseLandmarks.LeftAnkle] = kneeL + ankleOffset;
        world[PoseLandmarks.RightAnkle] = kneeR + ankleOffset;

        return new PoseFrame
        {
            CameraSlot = 0,
            FrameSeq = (uint)(tsDeltaMs / 100 + 1),
            TsDeltaMs = tsDeltaMs,
            Flags = PoseFrameFlags.TargetLocked | PoseFrameFlags.HasWorld,
            TargetScore = 0.95f,
            AspectRatio = 0.75f,
            ImageLandmarks = img,
            WorldLandmarks = world,
        };
    }

    [Fact]
    public async Task OpenAiCompatibleCoachClient_ParsesCompletion_AndDegradesOn503()
    {
        CoachLlmOptions opts = new() { Mode = "local", BaseUrl = "http://localhost:8080/v1", Model = "Qwen4-35B-A3B" };

        using HttpClient okHttp = new(new StubHttpHandler(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"Great depth! Rest 90 seconds."}}]}"""));
        using OpenAiCompatibleCoachClient okClient = new(okHttp, opts, NullLogger<OpenAiCompatibleCoachClient>.Instance);

        CoachDebriefResponse? ok = await okClient.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45));
        Assert.NotNull(ok);
        Assert.Equal("Great depth! Rest 90 seconds.", ok!.Text);

        using HttpClient failHttp = new(new StubHttpHandler(HttpStatusCode.ServiceUnavailable, "busy"));
        using OpenAiCompatibleCoachClient failClient = new(failHttp, opts, NullLogger<OpenAiCompatibleCoachClient>.Instance);
        Assert.Null(await failClient.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45)));

        DisabledCoachClient disabled = new();
        Assert.False(disabled.IsEnabled);
        Assert.Null(await disabled.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45)));
    }

    [Fact]
    public async Task ManagedUserSession_FullSetLifecycle_PersistsToPostgres18_AndReturnsDebrief()
    {
        await using NpgsqlDataSource ds = new NpgsqlDataSourceBuilder(ConnStr).Build();
        PostgresAccountRepository accounts = new(ds);
        PostgresWorkoutRepository workouts = new(ds);
        ExerciseCatalog catalog = ExerciseCatalog.LoadFromDirectory(FindExercisesDir());
        SessionHub hub = new(catalog, new FakeCoachLlm(), workouts);

        Guid accountId = Guid.NewGuid();
        // Pre-enroll the account with a real OIDC subject (matching production authZ flow)
        await accounts.EnsureAccountAsync(accountId, $"oidc:{accountId:N}", "Real Lifter");
        ManagedUserSession session = hub.GetOrCreate(accountId);

        RegisterSessionRequest regReq = new() { CorrelationId = 1 };
        regReq.Cameras.Add(new CameraInfo { CameraSlot = 0, DeviceId = "pixel10", AngleHint = CameraAngleHint.Left });
        regReq.Cameras.Add(new CameraInfo { CameraSlot = 1, DeviceId = "pixel5", AngleHint = CameraAngleHint.Front });

        RegisterSessionResponse regResp = await session.RegisterSessionAsync(regReq);
        Assert.Equal(1, regResp.CorrelationId);

        long startMs = session.Context.StartedAt.AddSeconds(2).ToUnixTimeMilliseconds();
        (StartSetResponse? startResp, ErrorResponse? err, IReadOnlyList<SensorControl> startCtrls) = session.StartSet(new StartSetRequest
        {
            CorrelationId = 2,
            ExerciseId = "back_squat",
            WeightKg = 100,
            TargetReps = 5,
            ClientTimestampMs = startMs,
        });
        Assert.Null(err);
        Assert.NotNull(startResp);
        Assert.Single(startCtrls);
        Assert.Equal(SensorMode.Active, startCtrls[0].Mode);

        // Stream a clean deep squat rep starting at t = 2500ms after session start
        int t = 2500;
        List<CoachCue> allCues = [];
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 115f, 90f, 88f, 85f, 125f, 135f, 150f, 165f, 168f, 170f })
        {
            allCues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t, angle)));
            t += 150;
        }
        Assert.Equal(1, session.Context.CompletedRepsInSet);
        Assert.Contains(allCues, c => c.RuleId == "rep_completed" && c.RepCount == 1 && c.AudioFocus == AudioFocusMode.None);

        long endMs = session.Context.StartedAt.AddSeconds(10).ToUnixTimeMilliseconds();
        (AckResponse ack, IReadOnlyList<SensorControl> endCtrls, CoachCue? debrief) = await session.EndSetAsync(new EndSetRequest
        {
            CorrelationId = 3,
            Rpe = 7.5,
            ClientTimestampMs = endMs,
        });

        Assert.Equal(3, ack.CorrelationId);
        Assert.Single(endCtrls);
        Assert.Equal(SensorMode.Idle, endCtrls[0].Mode);
        Assert.NotNull(debrief);
        Assert.Equal(AudioFocusMode.Pause, debrief!.AudioFocus);
        Assert.Contains("1 reps", debrief.Text);

        (AckResponse endSessionAck, _) = await session.EndSessionAsync(new EndSessionRequest
        {
            CorrelationId = 4,
            ClientTimestampMs = session.Context.StartedAt.AddSeconds(15).ToUnixTimeMilliseconds(),
        });
        Assert.Equal(4, endSessionAck.CorrelationId);

        // Verify the set and rep landed in PostgreSQL 18
        await using NpgsqlConnection conn = await ds.OpenConnectionAsync();
        await using NpgsqlCommand checkCmd = new("SELECT count(*) FROM exercise_rep WHERE account_id = $1;", conn);
        checkCmd.Parameters.AddWithValue(accountId);
        long repRows = (long)(await checkCmd.ExecuteScalarAsync())!;
        Assert.Equal(1L, repRows);
    }

    [Fact]
    public async Task ManagedUserSession_CleanRepEmitsSilentCount_AndShallow110SquatCountsAndFlags()
    {
        ExerciseCatalog catalog = ExerciseCatalog.LoadFromDirectory(FindExercisesDir());
        SessionHub hub = new(catalog, new DisabledCoachClient());
        ManagedUserSession session = hub.GetOrCreate(Guid.NewGuid());

        RegisterSessionRequest reg = new() { CorrelationId = 1 };
        reg.Cameras.Add(new CameraInfo { CameraSlot = 0, DeviceId = "pixel10", AngleHint = CameraAngleHint.Left });
        await session.RegisterSessionAsync(reg);

        session.StartSet(new StartSetRequest
        {
            CorrelationId = 2,
            ExerciseId = "back_squat",
            WeightKg = 60,
            TargetReps = 5,
        });

        // Rep 1: clean deep squat (bottoms at 85 deg)
        int t = 1000;
        List<CoachCue> rep1Cues = [];
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 115f, 95f, 88f, 85f, 125f, 130f, 140f, 165f, 168f, 170f })
        {
            rep1Cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t, angle)));
            t += 150;
        }
        Assert.Equal(1, session.Context.CompletedRepsInSet);
        Assert.Contains(rep1Cues, c => c.RuleId == "rep_completed" && c.RepCount == 1 && string.IsNullOrEmpty(c.Text) && c.AudioFocus == AudioFocusMode.None);

        // Rep 2: shallow squat (bottoms at 110 deg — should count AND fire shallow_depth)
        List<CoachCue> rep2Cues = [];
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 118f, 112f, 110f, 125f, 130f, 140f, 165f, 168f, 170f })
        {
            rep2Cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t, angle)));
            t += 150;
        }
        Assert.Equal(2, session.Context.CompletedRepsInSet);
        Assert.Contains(rep2Cues, c => c.RuleId == "shallow_depth" && c.Text == "A little deeper");
    }

    [Fact]
    public void JsonlSkeletonRecorder_RecordsRawFramesAndControlMarkers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"spotcheck-rec-{Guid.NewGuid():N}");
        try
        {
            Guid accountId = Guid.NewGuid();
            Guid sessionId = Guid.NewGuid();
            RecordingOptions opts = new() { Enabled = true, OutputDirectory = tempDir };
            using (JsonlSkeletonRecorder recorder = new(opts))
            {
                RegisterSessionRequest reg = new() { CorrelationId = 1 };
                reg.Cameras.Add(new CameraInfo { CameraSlot = 0, DeviceId = "pixel10", AngleHint = CameraAngleHint.Front });
                recorder.RecordSessionRegistered(accountId, sessionId, 1700000000000L, reg);
                recorder.RecordSetStarted(sessionId, new StartSetRequest { CorrelationId = 2, ExerciseId = "back_squat", WeightKg = 60, TargetReps = 5 });

                PoseFrame frame = BuildSquatPoseFrame(2500, 90f);
                byte[] fullWire = new byte[PoseFrame.FrameSizeWithWorld];
                int written = PoseFrame.EncodeFrame(frame, fullWire);
                recorder.RecordRawPoseFrame(sessionId, fullWire.AsSpan(1, written - 1), frame);

                recorder.RecordSetEnded(sessionId, new EndSetRequest { CorrelationId = 3 }, completedReps: 1);
                recorder.RecordSessionEnded(sessionId);
            }

            string[] files = Directory.GetFiles(tempDir, $"{sessionId:D}.jsonl", SearchOption.AllDirectories);
            Assert.Single(files);
            string[] lines = File.ReadAllLines(files[0]);
            Assert.Equal(5, lines.Length);
            Assert.Contains("session_registered", lines[0]);
            Assert.Contains("set_started", lines[1]);
            Assert.Contains("pose_frame", lines[2]);
            Assert.Contains("set_ended", lines[3]);
            Assert.Contains("session_ended", lines[4]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
