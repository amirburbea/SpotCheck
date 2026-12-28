using System.Numerics;
using System.Text.Json;
using SpotCheck.Core;
using SpotCheck.Protocol;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class Slice1Tests
{
    private static readonly int[] SquatJoints =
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

    private static ExerciseDefinition LoadBackSquat()
    {
        string path = FindRepoFile(Path.Combine("exercises", "back_squat.json"));
        string json = File.ReadAllText(path);
        JsonSerializerOptions opts = new() { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<ExerciseDefinition>(json, opts)!;
    }

    private static string FindRepoFile(string relativePath)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Could not locate '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    private static PoseFrame CreateCanonicalGoldenFrame()
    {
        ImageLandmark[] image = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(i => new ImageLandmark(
                X: (i % 10) / 10f,
                Y: (i / 33f),
                Visibility: 0.8f))
            .ToArray();

        Vector3[] world = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(i => new Vector3(
                (i - 16) * 0.05f,
                -0.4f + (i * 0.02f),
                0.15f))
            .ToArray();

        return new PoseFrame
        {
            CameraSlot = 1,
            FrameSeq = 1001,
            TsDeltaMs = 4567,
            Flags = PoseFrameFlags.TargetLocked | PoseFrameFlags.HasWorld,
            TargetScore = 0.9f,
            AspectRatio = 0.75f,
            ImageLandmarks = image,
            WorldLandmarks = world,
        };
    }

    [Fact]
    public void PoseFrame_MatchesSharedGoldenBinaryFixture()
    {
        string goldenPath = FindRepoFile(Path.Combine("tests", "fixtures", "pose_frame_golden.bin"));
        byte[] expected = File.ReadAllBytes(goldenPath);

        PoseFrame frame = CreateCanonicalGoldenFrame();
        byte[] actual = new byte[PoseFrame.FrameSizeWithWorld];
        int written = PoseFrame.EncodeFrame(frame, actual);

        Assert.Equal(PoseFrame.FrameSizeWithWorld, written);
        Assert.Equal(expected, actual);

        PoseFrame decoded = PoseFrame.DecodeBody(actual.AsSpan(1));
        Assert.Equal((byte)1, decoded.CameraSlot);
        Assert.Equal(1001u, decoded.FrameSeq);
        Assert.Equal(4567, decoded.TsDeltaMs);
        Assert.NotNull(decoded.WorldLandmarks);
    }

    [Fact]
    public void RepStateMachine_CountsCleanDeepSquat_WithoutFlags()
    {
        RepStateMachine sm = new(LoadBackSquat());
        Dictionary<string, float> metrics = new() { ["kneeValgus"] = 0.01f, ["torsoLean"] = 25f };
        RepCompletedEvent? completed = null;
        List<TriggeredCue> allCues = [];

        void Push(int ts, float kneeAngle)
        {
            metrics["kneeAngle"] = kneeAngle;
            RepStepResult res = sm.Update(ts, metrics, activeAngleHint: CameraAngle.Side);
            if (res.CompletedRep is not null)
            {
                completed = res.CompletedRep;
            }

            allCues.AddRange(res.Cues);
        }

        int t = 0;
        foreach (float a in new[] { 170f, 150f, 145f, 140f, 115f, 75f, 70f, 65f, 125f, 135f, 150f, 165f, 168f, 170f })
        {
            Push(t, a);
            t += 150;
        }

        Assert.NotNull(completed);
        Assert.Equal(1, completed!.RepNumber);
        Assert.Empty(completed.FormFlags);
        Assert.Empty(allCues);
    }

    [Fact]
    public void RepStateMachine_ShallowSquat_TriggersShallowDepthCue()
    {
        RepStateMachine sm = new(LoadBackSquat());
        Dictionary<string, float> metrics = new() { ["kneeValgus"] = 0.01f, ["torsoLean"] = 25f };
        RepCompletedEvent? completed = null;
        List<TriggeredCue> allCues = [];

        void Push(int ts, float kneeAngle)
        {
            metrics["kneeAngle"] = kneeAngle;
            RepStepResult res = sm.Update(ts, metrics, activeAngleHint: CameraAngle.Side);
            if (res.CompletedRep is not null)
            {
                completed = res.CompletedRep;
            }

            allCues.AddRange(res.Cues);
        }

        int t = 0;
        // Reaches bottomThreshold (<= 120) at 110, which counts AND violates shallow_depth (gt 95)
        foreach (float a in new[] { 170f, 150f, 145f, 140f, 118f, 112f, 110f, 125f, 135f, 150f, 165f, 168f, 170f })
        {
            Push(t, a);
            t += 150;
        }

        Assert.NotNull(completed);
        Assert.Contains("shallow_depth", completed!.FormFlags);
        Assert.Contains(allCues, c => c.RuleId == "shallow_depth" && c.AudioFocus == RuleAudioFocus.Duck);
    }

    [Fact]
    public void LateralOffset_IsSignedMedial_OnlyFlagsKneesInNotKneesOut()
    {
        ExerciseDefinition squat = LoadBackSquat();

        // Knees collapsed inward (valgus) by 8 cm: left hip at +0.15, left knee at +0.07; right hip at -0.15, right knee at -0.07
        Vector3[] kneesIn = new Vector3[PoseFrame.LandmarkCount];
        kneesIn[PoseLandmarks.LeftHip] = new Vector3(0.15f, -0.5f, 0f);
        kneesIn[PoseLandmarks.RightHip] = new Vector3(-0.15f, -0.5f, 0f);
        kneesIn[PoseLandmarks.LeftKnee] = new Vector3(0.07f, 0f, 0f);
        kneesIn[PoseLandmarks.RightKnee] = new Vector3(-0.07f, 0f, 0f);
        kneesIn[PoseLandmarks.LeftAnkle] = new Vector3(0.15f, 0.5f, 0f);
        kneesIn[PoseLandmarks.RightAnkle] = new Vector3(-0.15f, 0.5f, 0f);

        Dictionary<string, float> inMetrics = ExerciseMetricEvaluator.Evaluate(squat, kneesIn);
        Assert.InRange(inMetrics["kneeValgus"], 0.075f, 0.085f);

        // Knees pushed outward (external rotation) by 8 cm: left knee at +0.23, right knee at -0.23
        Vector3[] kneesOut = (Vector3[])kneesIn.Clone();
        kneesOut[PoseLandmarks.LeftKnee] = new Vector3(0.23f, 0f, 0f);
        kneesOut[PoseLandmarks.RightKnee] = new Vector3(-0.23f, 0f, 0f);

        Dictionary<string, float> outMetrics = ExerciseMetricEvaluator.Evaluate(squat, kneesOut);
        Assert.InRange(outMetrics["kneeValgus"], -0.085f, -0.075f);
    }

    [Fact]
    public void CameraFusion_AppliesHysteresis_AndFailsOverOnOcclusion()
    {
        CameraFusion fusion = new(switchHysteresisFrames: 3, switchMargin: 0.1f, minUsableConfidence: 0.35f);

        // Lock onto camera 0
        CameraSelectionResult r0 = fusion.SelectActiveCamera(new Dictionary<byte, float> { [0] = 0.75f, [1] = 0.70f });
        Assert.Equal((byte)0, r0.ActiveCameraSlot);
        Assert.True(r0.SwitchedCamera);

        // Camera 1 beats camera 0 by > margin, but needs 3 consecutive frames
        Assert.Equal((byte)0, fusion.SelectActiveCamera(new Dictionary<byte, float> { [0] = 0.70f, [1] = 0.90f }).ActiveCameraSlot);
        Assert.Equal((byte)0, fusion.SelectActiveCamera(new Dictionary<byte, float> { [0] = 0.70f, [1] = 0.90f }).ActiveCameraSlot);
        CameraSelectionResult switched = fusion.SelectActiveCamera(new Dictionary<byte, float> { [0] = 0.70f, [1] = 0.90f });
        Assert.Equal((byte)1, switched.ActiveCameraSlot);
        Assert.True(switched.SwitchedCamera);

        // Camera 1 suddenly drops out of frame -> immediate failover to camera 0
        CameraSelectionResult failover = fusion.SelectActiveCamera(new Dictionary<byte, float> { [0] = 0.65f, [1] = 0.10f });
        Assert.Equal((byte)0, failover.ActiveCameraSlot);
        Assert.True(failover.SwitchedCamera);
    }

    [Fact]
    public void CameraFusion_PenalizesEdgeClippedAndUnlockedFrames()
    {
        CameraFusion fusion = new();
        PoseFrame locked = CreateCanonicalGoldenFrame();
        float cleanScore = fusion.ScoreFrame(locked, SquatJoints);

        PoseFrame unlocked = new()
        {
            CameraSlot = 0,
            Flags = PoseFrameFlags.HasWorld,
            TargetScore = 0.9f,
            AspectRatio = 0.75f,
            ImageLandmarks = locked.ImageLandmarks,
            WorldLandmarks = locked.WorldLandmarks,
        };
        Assert.Equal(0f, fusion.ScoreFrame(unlocked, SquatJoints));

        PoseFrame clipped = new()
        {
            CameraSlot = 0,
            Flags = PoseFrameFlags.TargetLocked | PoseFrameFlags.HasWorld | PoseFrameFlags.EdgeClipped,
            TargetScore = 0.9f,
            AspectRatio = 0.75f,
            ImageLandmarks = locked.ImageLandmarks,
            WorldLandmarks = locked.WorldLandmarks,
        };
        Assert.True(fusion.ScoreFrame(clipped, SquatJoints) < cleanScore);
    }
}
