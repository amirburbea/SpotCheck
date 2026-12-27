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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class FakeCoachLlm : ICoachLlmClient
    {
        public bool IsEnabled => true;

        public Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default) =>
            Task.FromResult<CoachDebriefResponse?>(new CoachDebriefResponse($"Solid {request.CompletedReps} reps on {request.ExerciseId}. Take 2 minutes."));

        public Task<string?> AnswerVoiceQueryAsync(string transcript, string sessionContextJson, CancellationToken ct = default) =>
            Task.FromResult<string?>("Try a goblet squat if the rack is taken.");
    }

    private static string FindExercisesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "exercises");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate exercises directory.");
    }

    private static PoseFrame BuildSquatPoseFrame(int tsDeltaMs, float kneeAngleDeg)
    {
        var img = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(_ => new ImageLandmark(0.5f, 0.5f, 0.95f))
            .ToArray();

        float rad = kneeAngleDeg * (MathF.PI / 180f);
        // Hip above knee (0, -0.5, 0); ankle rotated by kneeAngleDeg from hip vector
        var hipL = new Vector3(-0.15f, -0.5f, 0f);
        var hipR = new Vector3(0.15f, -0.5f, 0f);
        var kneeL = new Vector3(-0.15f, 0f, 0f);
        var kneeR = new Vector3(0.15f, 0f, 0f);
        var ankleOffset = new Vector3(0f, -0.5f * MathF.Cos(rad), 0.5f * MathF.Sin(rad));

        var world = new Vector3[PoseFrame.LandmarkCount];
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
        var opts = new CoachLlmOptions { Mode = "local", BaseUrl = "http://localhost:8080/v1", Model = "Qwen4-35B-A3B" };

        using var okHttp = new HttpClient(new StubHttpHandler(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"Great depth! Rest 90 seconds."}}]}"""));
        using var okClient = new OpenAiCompatibleCoachClient(okHttp, opts, NullLogger<OpenAiCompatibleCoachClient>.Instance);

        CoachDebriefResponse? ok = await okClient.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45));
        Assert.NotNull(ok);
        Assert.Equal("Great depth! Rest 90 seconds.", ok!.Text);

        using var failHttp = new HttpClient(new StubHttpHandler(HttpStatusCode.ServiceUnavailable, "busy"));
        using var failClient = new OpenAiCompatibleCoachClient(failHttp, opts, NullLogger<OpenAiCompatibleCoachClient>.Instance);
        Assert.Null(await failClient.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45)));

        var disabled = new DisabledCoachClient();
        Assert.False(disabled.IsEnabled);
        Assert.Null(await disabled.GenerateSetDebriefAsync(
            new CoachDebriefRequest("back_squat", 100m, 5, 8m, 5, 120, false, [], 45)));
    }

    [Fact]
    public async Task ManagedUserSession_FullSetLifecycle_PersistsToPostgres18_AndReturnsDebrief()
    {
        await using NpgsqlDataSource ds = new NpgsqlDataSourceBuilder(ConnStr).Build();
        var accounts = new PostgresAccountRepository(ds);
        var workouts = new PostgresWorkoutRepository(ds);
        var catalog = ExerciseCatalog.LoadFromDirectory(FindExercisesDir());
        var hub = new SessionHub(catalog, new FakeCoachLlm(), accounts, workouts);

        Guid accountId = Guid.NewGuid();
        ManagedUserSession session = hub.GetOrCreate(accountId);

        var regReq = new RegisterSessionRequest { CorrelationId = 1 };
        regReq.Cameras.Add(new CameraInfo { CameraSlot = 0, DeviceId = "pixel10", AngleHint = CameraAngleHint.Left });
        regReq.Cameras.Add(new CameraInfo { CameraSlot = 1, DeviceId = "pixel5", AngleHint = CameraAngleHint.Front });

        RegisterSessionResponse regResp = await session.RegisterSessionAsync(regReq);
        Assert.Equal(1, regResp.CorrelationId);

        long startMs = session.Context.StartedAt.AddSeconds(2).ToUnixTimeMilliseconds();
        var (startResp, err, startCtrls) = session.StartSet(new StartSetRequest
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
        foreach (float angle in new[] { 170f, 150f, 145f, 140f, 120f, 90f, 88f, 85f, 105f, 110f, 120f, 165f, 168f, 170f })
        {
            session.IngestPoseFrame(BuildSquatPoseFrame(t, angle));
            t += 150;
        }
        Assert.Equal(1, session.Context.CompletedRepsInSet);

        long endMs = session.Context.StartedAt.AddSeconds(10).ToUnixTimeMilliseconds();
        var (ack, endCtrls, debrief) = await session.EndSetAsync(new EndSetRequest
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

        // Verify the set and rep landed in PostgreSQL 18
        await using NpgsqlConnection conn = await ds.OpenConnectionAsync();
        await using var checkCmd = new NpgsqlCommand("SELECT count(*) FROM exercise_rep WHERE account_id = $1;", conn);
        checkCmd.Parameters.AddWithValue(accountId);
        long repRows = (long)(await checkCmd.ExecuteScalarAsync())!;
        Assert.Equal(1L, repRows);
    }
}
