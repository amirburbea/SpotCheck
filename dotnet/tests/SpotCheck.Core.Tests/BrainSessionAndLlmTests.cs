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
        public CoachDebriefRequest? LastDebrief { get; private set; }

        public async Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default)
        {
            this.LastDebrief = request;
            return new($"Solid {request.CompletedReps} reps on {request.ExerciseId}. Take 2 minutes.");
        }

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

    private static PoseFrame BuildSquatPoseFrame(int tsDeltaMs, float kneeAngleDeg, byte slot = 0, float targetScore = 0.95f)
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
            CameraSlot = slot,
            FrameSeq = (uint)(tsDeltaMs / 100 + 1),
            TsDeltaMs = tsDeltaMs,
            Flags = PoseFrameFlags.TargetLocked | PoseFrameFlags.HasWorld,
            TargetScore = targetScore,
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
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 115f, 75f, 70f, 65f, 125f, 135f, 150f, 165f, 168f, 170f })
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
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 115f, 75f, 70f, 65f, 125f, 130f, 140f, 165f, 168f, 170f })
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

    private static readonly float[] DeepRep = [170f, 150f, 145f, 140f, 115f, 75f, 70f, 65f, 125f, 135f, 150f, 165f, 168f, 170f];
    private static readonly float[] ShallowRep = [170f, 150f, 145f, 140f, 118f, 112f, 110f, 125f, 130f, 140f, 165f, 168f, 170f];

    private static async Task RunDeepSetAsync(ManagedUserSession session)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        (_, ErrorResponse? error, _) = session.StartSet(new StartSetRequest { ExerciseId = "back_squat", WeightKg = 20, ClientTimestampMs = nowMs });
        Assert.Null(error);
        int t = (int)(nowMs - session.Context.StartedAt.ToUnixTimeMilliseconds()) + 100;
        foreach (float angle in DeepRep)
        {
            session.IngestPoseFrame(BuildSquatPoseFrame(t, angle));
            t += 150;
        }

        await session.EndSetAsync(new EndSetRequest { ClientTimestampMs = nowMs + 3000 });
    }

    private static async Task ExecuteForAccountAsync(NpgsqlDataSource ds, string sql, Guid accountId)
    {
        await using NpgsqlCommand cmd = ds.CreateCommand(sql);
        cmd.Parameters.AddWithValue(accountId);
        await cmd.ExecuteNonQueryAsync();
    }

    // Touches only this test's account so running tests never closes a real workout early.
    private static Task BackdateHeartbeatAsync(NpgsqlDataSource ds, Guid accountId) =>
        ExecuteForAccountAsync(ds, "UPDATE workout_session SET last_heartbeat_at = now() - interval '20 minutes' WHERE account_id = $1 AND status = 'active';", accountId);

    private static async Task<long> CountSetsAsync(NpgsqlDataSource ds, Guid accountId)
    {
        await using NpgsqlCommand cmd = ds.CreateCommand("SELECT count(*) FROM exercise_set WHERE account_id = $1;");
        cmd.Parameters.AddWithValue(accountId);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task WithEnrolledAccountAsync(Func<NpgsqlDataSource, PostgresWorkoutRepository, Guid, Task> test)
    {
        await using NpgsqlDataSource ds = new NpgsqlDataSourceBuilder(ConnStr).Build();
        Guid accountId = Guid.NewGuid();
        await new PostgresAccountRepository(ds).EnsureAccountAsync(accountId, $"oidc:{accountId:N}", "Session Test Lifter");
        try
        {
            await test(ds, new PostgresWorkoutRepository(ds), accountId);
        }
        finally
        {
            foreach (string table in new[] { "exercise_rep", "exercise_set", "workout_session", "account" })
            {
                await ExecuteForAccountAsync(ds, $"DELETE FROM {table} WHERE account_id = $1;", accountId);
            }
        }
    }

    private static SessionHub NewHub(IWorkoutRepository workouts) =>
        new(ExerciseCatalog.LoadFromDirectory(FindExercisesDir()), new DisabledCoachClient(), workouts) { FirstRetryDelay = TimeSpan.FromMilliseconds(20) };

    private enum DbFault
    {
        None,
        Unreachable,
        ReplyLost, // the write is stored, but the caller sees an error
    }

    /// <summary>Real database behind a connection that can fail.</summary>
    private sealed class FaultyWorkoutRepository(IWorkoutRepository inner) : IWorkoutRepository
    {
        public volatile DbFault Fault;
        public int Attempts;

        public Task OpenSessionAsync(Guid accountId, DateTimeOffset startedAt, Guid? gymId, CancellationToken ct = default) =>
            this.RunAsync(() => inner.OpenSessionAsync(accountId, startedAt, gymId, ct));

        public Task<bool> TouchSessionHeartbeatAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset heartbeatAt, CancellationToken ct = default) =>
            inner.TouchSessionHeartbeatAsync(accountId, startedAt, heartbeatAt, ct);

        public Task CompleteSessionAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset endedAt, string summaryJson, CancellationToken ct = default) =>
            this.RunAsync(() => inner.CompleteSessionAsync(accountId, startedAt, endedAt, summaryJson, ct));

        public Task CommitCompletedSetAsync(CompletedSetPayload set, CancellationToken ct = default) =>
            this.RunAsync(() => inner.CommitCompletedSetAsync(set, ct));

        public Task<int> SweepAbandonedSessionsAsync(TimeSpan idleThreshold, CancellationToken ct = default) =>
            inner.SweepAbandonedSessionsAsync(idleThreshold, ct);

        private async Task RunAsync(Func<Task> write)
        {
            Interlocked.Increment(ref this.Attempts);
            DbFault fault = this.Fault;
            if (fault != DbFault.Unreachable)
            {
                await write();
            }

            if (fault != DbFault.None)
            {
                throw new NpgsqlException("Simulated connection failure", new IOException());
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<string?> SessionStatusAsync(NpgsqlDataSource ds, Guid accountId)
    {
        await using NpgsqlCommand cmd = ds.CreateCommand("SELECT status FROM workout_session WHERE account_id = $1 ORDER BY session_period DESC LIMIT 1;");
        cmd.Parameters.AddWithValue(accountId);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    [Fact]
    public Task DatabaseOutage_KeepsWholeWorkoutAndSavesItInOrder() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        FaultyWorkoutRepository faulty = new(workouts) { Fault = DbFault.Unreachable };
        SessionHub hub = NewHub(faulty);
        WorkoutSaveQueue saves = hub.SavesFor(accountId);
        ManagedUserSession session = hub.GetOrCreate(accountId);

        await session.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(session);
        Assert.Equal(new SaveQueueStatus(PendingSets: 1, FailedSets: 0), saves.Status);

        await session.EndSessionAsync(new EndSessionRequest { ClientTimestampMs = DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds() });
        hub.Remove(accountId);
        Assert.Equal(0L, await CountSetsAsync(ds, accountId));

        faulty.Fault = DbFault.None;
        await WaitUntilAsync(() => saves.Status.PendingSets == 0);
        await saves.EnqueueAsync("wait for everything queued", _ => Task.CompletedTask);
        Assert.Equal(new SaveQueueStatus(0, 0), saves.Status);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
        Assert.Equal("completed", await SessionStatusAsync(ds, accountId));
    });

    [Fact]
    public Task LongOutage_SweeperClosesWorkout_SetIsStillSaved() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        FaultyWorkoutRepository faulty = new(workouts);
        SessionHub hub = NewHub(faulty);
        ManagedUserSession session = hub.GetOrCreate(accountId);
        await session.RegisterSessionAsync(new RegisterSessionRequest());

        faulty.Fault = DbFault.Unreachable;
        await RunDeepSetAsync(session);
        await BackdateHeartbeatAsync(ds, accountId);
        await workouts.SweepAbandonedSessionsAsync(StaleSessionSweeper.IdleThreshold);
        Assert.Equal("abandoned", await SessionStatusAsync(ds, accountId));

        faulty.Fault = DbFault.None;
        await WaitUntilAsync(() => hub.SavesFor(accountId).Status.PendingSets == 0);
        Assert.Equal(0, hub.SavesFor(accountId).Status.FailedSets);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task LostReply_RetriesWithoutStoringTwiceOrFailing() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        FaultyWorkoutRepository faulty = new(workouts) { Fault = DbFault.ReplyLost };
        SessionHub hub = NewHub(faulty);
        ManagedUserSession session = hub.GetOrCreate(accountId);

        Task register = session.RegisterSessionAsync(new RegisterSessionRequest());
        await WaitUntilAsync(() => Volatile.Read(ref faulty.Attempts) >= 2);
        faulty.Fault = DbFault.None;
        await register;

        faulty.Fault = DbFault.ReplyLost;
        int before = Volatile.Read(ref faulty.Attempts);
        Task set = RunDeepSetAsync(session);
        await WaitUntilAsync(() => Volatile.Read(ref faulty.Attempts) >= before + 2);
        faulty.Fault = DbFault.None;
        await set;

        await WaitUntilAsync(() => hub.SavesFor(accountId).Status.PendingSets == 0);
        Assert.Equal(0, hub.SavesFor(accountId).Status.FailedSets);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task RefusedSet_IsReportedAndDoesNotBlockTheNextOne() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        SessionHub hub = NewHub(workouts);
        ManagedUserSession session = hub.GetOrCreate(accountId);
        await session.RegisterSessionAsync(new RegisterSessionRequest());

        long beforeWorkoutMs = session.Context.StartedAt.AddMinutes(-5).ToUnixTimeMilliseconds();
        session.StartSet(new StartSetRequest { ExerciseId = "back_squat", ClientTimestampMs = beforeWorkoutMs });
        await session.EndSetAsync(new EndSetRequest { ClientTimestampMs = beforeWorkoutMs + 1000 });
        await RunDeepSetAsync(session);

        await WaitUntilAsync(() => hub.SavesFor(accountId).Status.PendingSets == 0);
        Assert.Equal(1, hub.SavesFor(accountId).Status.FailedSets);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task Heartbeat_KeepsLongWarmupFromLosingTheFirstSet() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        ManagedUserSession session = NewHub(workouts).GetOrCreate(accountId);
        await session.RegisterSessionAsync(new RegisterSessionRequest());

        await BackdateHeartbeatAsync(ds, accountId);
        Assert.True(await session.HeartbeatAsync());
        await workouts.SweepAbandonedSessionsAsync(StaleSessionSweeper.IdleThreshold);

        await RunDeepSetAsync(session);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task SecondWorkout_AfterEndingFirst_StartsFreshAndSaves() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        SessionHub hub = NewHub(workouts);
        ManagedUserSession first = await hub.ResumeOrCreateAsync(accountId);
        await first.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(first);
        await Task.Delay(3100); // let the first set's end time pass
        await first.EndSessionAsync(new EndSessionRequest());

        (StartSetResponse? response, ErrorResponse? error, _) = first.StartSet(new StartSetRequest { ExerciseId = "back_squat" });
        Assert.Null(response);
        Assert.NotNull(error);

        DateTimeOffset beforeSecond = DateTimeOffset.UtcNow;
        ManagedUserSession second = await hub.ResumeOrCreateAsync(accountId);
        Assert.NotSame(first, second);
        Assert.True(second.Context.StartedAt >= beforeSecond);
        await second.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(second);
        Assert.Equal(2L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task Reconnect_AfterSweep_StartsNewSessionAndSaves() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        SessionHub hub = NewHub(workouts);
        ManagedUserSession first = await hub.ResumeOrCreateAsync(accountId);
        await first.RegisterSessionAsync(new RegisterSessionRequest());
        await Task.Delay(1100); // the sweeper gives a session at least one second
        await BackdateHeartbeatAsync(ds, accountId);
        await workouts.SweepAbandonedSessionsAsync(StaleSessionSweeper.IdleThreshold);

        ManagedUserSession second = await hub.ResumeOrCreateAsync(accountId);
        Assert.NotSame(first, second);
        await second.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(second);
        Assert.Equal(1L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public Task BrainRestart_WithSessionStillOpen_KeepsOldSetsAndSavesNewOnes() => WithEnrolledAccountAsync(async (ds, workouts, accountId) =>
    {
        ManagedUserSession before = NewHub(workouts).GetOrCreate(accountId);
        await before.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(before);
        await Task.Delay(3100);

        ManagedUserSession after = NewHub(workouts).GetOrCreate(accountId);
        await after.RegisterSessionAsync(new RegisterSessionRequest());
        await RunDeepSetAsync(after);
        Assert.Equal(2L, await CountSetsAsync(ds, accountId));
    });

    [Fact]
    public async Task ResumeOrCreate_KeepsBriefDrops_AndReplacesIdleSessions()
    {
        ExerciseCatalog catalog = ExerciseCatalog.LoadFromDirectory(FindExercisesDir());
        Guid accountId = Guid.NewGuid();

        SessionHub hub = new(catalog, new DisabledCoachClient());
        Assert.Same(await hub.ResumeOrCreateAsync(accountId), await hub.ResumeOrCreateAsync(accountId));

        SessionHub impatientHub = new(catalog, new DisabledCoachClient()) { IdleThreshold = TimeSpan.FromMilliseconds(50) };
        ManagedUserSession first = impatientHub.GetOrCreate(accountId);
        await Task.Delay(150);
        Assert.NotSame(first, await impatientHub.ResumeOrCreateAsync(accountId));
    }

    [Theory]
    [InlineData(0.92f, 0.90f, 0, true)] // front camera leads
    [InlineData(0.70f, 0.95f, 0, true)] // side camera leads
    [InlineData(0.92f, 0.20f, 0, false)] // side view too poor to trust
    [InlineData(0.92f, 0.90f, 2000, false)] // side view out of date
    public async Task ShallowDepth_IsJudgedByTheSideCamera(float frontScore, float sideScore, int sideLagMs, bool expectCue)
    {
        SessionHub hub = new(ExerciseCatalog.LoadFromDirectory(FindExercisesDir()), new DisabledCoachClient());
        ManagedUserSession session = hub.GetOrCreate(Guid.NewGuid());
        RegisterSessionRequest reg = new();
        reg.Cameras.Add(new CameraInfo { CameraSlot = 0, AngleHint = CameraAngleHint.Front });
        reg.Cameras.Add(new CameraInfo { CameraSlot = 1, AngleHint = CameraAngleHint.Left });
        await session.RegisterSessionAsync(reg);
        session.StartSet(new StartSetRequest { ExerciseId = "back_squat" });

        List<CoachCue> cues = [];
        int t = 5000;
        foreach (float angle in ShallowRep)
        {
            cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t, angle, slot: 0, targetScore: frontScore)));
            cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t + 40 - sideLagMs, angle, slot: 1, targetScore: sideScore)));
            t += 150;
        }

        Assert.Equal(1, session.Context.CompletedRepsInSet);
        Assert.Equal(expectCue, cues.Any(c => c.RuleId == "shallow_depth"));
    }

    [Theory]
    [InlineData(0, false)] // "Open" on the phone
    [InlineData(45, true)]
    [InlineData(null, true)] // omitted means 60
    public async Task TargetDuration_ZeroMeansNoTimeLimit(int? targetDurationMin, bool expectRemaining)
    {
        FakeCoachLlm llm = new();
        SessionHub hub = new(ExerciseCatalog.LoadFromDirectory(FindExercisesDir()), llm);
        ManagedUserSession session = hub.GetOrCreate(Guid.NewGuid());
        RegisterSessionRequest reg = new();
        if (targetDurationMin is not null)
        {
            reg.TargetDurationMin = targetDurationMin.Value;
        }

        await session.RegisterSessionAsync(reg);
        session.StartSet(new StartSetRequest { ExerciseId = "back_squat" });
        await session.EndSetAsync(new EndSetRequest());

        Assert.NotNull(llm.LastDebrief);
        Assert.Equal(expectRemaining, llm.LastDebrief.RemainingSessionMinutes is not null);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ms;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => this._ms;
        public void Advance(int ms) => this._ms += ms;
    }

    [Theory]
    [InlineData(true)] // companion goes silent between reps
    [InlineData(false)] // companion goes silent partway down
    public async Task CompanionDropout_HandsRepCountingToTheMainCamera(bool betweenReps)
    {
        ManualClock clock = new();
        SessionHub hub = new(ExerciseCatalog.LoadFromDirectory(FindExercisesDir()), new DisabledCoachClient()) { Clock = clock };
        ManagedUserSession session = hub.GetOrCreate(Guid.NewGuid());
        RegisterSessionRequest reg = new();
        reg.Cameras.Add(new CameraInfo { CameraSlot = 0, AngleHint = CameraAngleHint.Front });
        reg.Cameras.Add(new CameraInfo { CameraSlot = 1, AngleHint = CameraAngleHint.Left });
        await session.RegisterSessionAsync(reg);
        session.StartSet(new StartSetRequest { ExerciseId = "back_squat" });

        int t = 1000;
        void Step(float angle, bool companionAlive)
        {
            if (companionAlive)
            {
                session.IngestPoseFrame(BuildSquatPoseFrame(t, angle, slot: 1, targetScore: 0.90f));
            }

            // Slightly better than the companion, but inside the margin needed to take over from a live camera.
            session.IngestPoseFrame(BuildSquatPoseFrame(t + 20, angle, slot: 0, targetScore: 0.92f));
            t += 150;
            clock.Advance(150);
        }

        foreach (float angle in DeepRep)
        {
            Step(angle, companionAlive: true);
        }
        Assert.Equal(1, session.Context.CompletedRepsInSet);

        if (!betweenReps)
        {
            foreach (float angle in new[] { 150f, 145f, 140f })
            {
                Step(angle, companionAlive: true);
            }
        }

        // Hold while the silence limit passes, then finish a rep seen only by the main camera.
        for (int i = 0; i < 8; i++)
        {
            Step(betweenReps ? 170f : 140f, companionAlive: false);
        }
        foreach (float angle in DeepRep.Skip(betweenReps ? 0 : 4))
        {
            Step(angle, companionAlive: false);
        }
        Assert.Equal(2, session.Context.CompletedRepsInSet);
    }

    [Theory]
    [InlineData(true, false)] // front misreads a deep rep as shallow; side sees full depth
    [InlineData(false, true)] // front misreads a shallow rep as deep; side sees it is short
    public async Task ShallowDepth_TrustsSideCameraWhenCamerasDisagree(bool frontSeesShallow, bool expectCue)
    {
        SessionHub hub = new(ExerciseCatalog.LoadFromDirectory(FindExercisesDir()), new DisabledCoachClient());
        ManagedUserSession session = hub.GetOrCreate(Guid.NewGuid());
        RegisterSessionRequest reg = new();
        reg.Cameras.Add(new CameraInfo { CameraSlot = 0, AngleHint = CameraAngleHint.Front });
        reg.Cameras.Add(new CameraInfo { CameraSlot = 1, AngleHint = CameraAngleHint.Left });
        await session.RegisterSessionAsync(reg);
        session.StartSet(new StartSetRequest { ExerciseId = "back_squat" });

        float[] front = frontSeesShallow ? ShallowRep : DeepRep;
        float[] side = frontSeesShallow ? DeepRep : ShallowRep;
        List<CoachCue> cues = [];
        for (int i = 0; i < Math.Min(front.Length, side.Length); i++)
        {
            int t = 1000 + (i * 150);
            cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t, front[i], slot: 0, targetScore: 0.92f)));
            cues.AddRange(session.IngestPoseFrame(BuildSquatPoseFrame(t + 40, side[i], slot: 1, targetScore: 0.90f)));
        }

        Assert.Equal(expectCue, cues.Any(c => c.RuleId == "shallow_depth"));
    }
}
