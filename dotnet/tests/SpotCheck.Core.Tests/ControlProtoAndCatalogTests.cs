using System.Numerics;
using SpotCheck.Core;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class ControlProtoAndCatalogTests
{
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

    [Fact]
    public void ControlProto_Edition2023_ExplicitPresenceAndFramingRoundTrip()
    {
        EndSetRequest endNoRpe = new() { CorrelationId = 10, Notes = "clean" };
        Assert.False(endNoRpe.HasRpe);
        Assert.True(endNoRpe.HasNotes);

        EndSetRequest endWithRpe = new() { CorrelationId = 11, Rpe = 8.5 };
        byte[] frame = FrameCodec.EncodeControl(MessageType.EndSetRequest, endWithRpe);

        Assert.Equal(MessageType.EndSetRequest, FrameCodec.ReadMessageType(frame));
        EndSetRequest decoded = EndSetRequest.Parser.ParseFrom(frame.AsSpan(1));
        Assert.True(decoded.HasRpe);
        Assert.Equal(8.5, decoded.Rpe, precision: 6);
        Assert.False(decoded.HasNotes);
    }

    [Fact]
    public void ExerciseCatalog_LoadsBackSquat_AndEvaluatesMetrics()
    {
        ExerciseCatalog catalog = ExerciseCatalog.LoadFromDirectory(FindExercisesDir());
        Assert.True(catalog.TryGet("back_squat", out ExerciseDefinition squat));
        Assert.Equal(4, squat.Metrics.Count);

        Vector3[] world = new Vector3[PoseFrame.LandmarkCount];
        // Upright standing pose with right-angle knees (hip above knee, ankle behind knee -> 90 deg)
        world[PoseLandmarks.LeftShoulder] = new Vector3(-0.2f, -1.0f, 0f);
        world[PoseLandmarks.RightShoulder] = new Vector3(0.2f, -1.0f, 0f);
        world[PoseLandmarks.LeftHip] = new Vector3(-0.2f, -0.5f, 0f);
        world[PoseLandmarks.RightHip] = new Vector3(0.2f, -0.5f, 0f);
        world[PoseLandmarks.LeftKnee] = new Vector3(-0.2f, 0.0f, 0f);
        world[PoseLandmarks.RightKnee] = new Vector3(0.2f, 0.0f, 0f);
        world[PoseLandmarks.LeftAnkle] = new Vector3(-0.2f, 0.0f, 0.5f);
        world[PoseLandmarks.RightAnkle] = new Vector3(0.2f, 0.0f, 0.5f);

        Dictionary<string, float> metrics = ExerciseMetricEvaluator.Evaluate(squat, world);
        Assert.Equal(90f, metrics["kneeAngle"], precision: 1);
        Assert.Equal(0f, metrics["torsoLean"], precision: 1);
        Assert.Equal(0f, metrics["kneeSymmetry"], precision: 2);
        Assert.Equal(0f, metrics["kneeValgus"], precision: 2);
    }

    [Fact]
    public void ExerciseCatalog_ReloadFromDirectory_HotUpdatesAndPreservesLastGoodOnInvalidJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"spotcheck-ex-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string file = Path.Combine(tempDir, "bench_press.json");
            File.WriteAllText(file, """{ "id": "bench_press", "displayName": "Bench Press" }""");

            ExerciseCatalog catalog = ExerciseCatalog.LoadFromDirectory(tempDir);
            Assert.True(catalog.TryGet("bench_press", out ExerciseDefinition v1));
            Assert.Equal("Bench Press", v1.DisplayName);

            // Modify existing + add a new lift
            File.WriteAllText(file, """{ "id": "bench_press", "displayName": "Barbell Bench Press" }""");
            File.WriteAllText(Path.Combine(tempDir, "deadlift.json"), """{ "id": "deadlift", "displayName": "Deadlift" }""");

            ExerciseReloadResult ok = catalog.ReloadFromDirectory(tempDir);
            Assert.Empty(ok.Errors);
            Assert.Equal(2, ok.LoadedCount);
            Assert.True(catalog.TryGet("bench_press", out ExerciseDefinition v2));
            Assert.Equal("Barbell Bench Press", v2.DisplayName);
            Assert.True(catalog.TryGet("deadlift", out _));

            // Save malformed JSON -> keeps previous valid bench_press and reports error
            File.WriteAllText(file, "{ invalid json");
            ExerciseReloadResult bad = catalog.ReloadFromDirectory(tempDir);
            Assert.Single(bad.Errors);
            Assert.True(catalog.TryGet("bench_press", out ExerciseDefinition preserved));
            Assert.Equal("Barbell Bench Press", preserved.DisplayName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
