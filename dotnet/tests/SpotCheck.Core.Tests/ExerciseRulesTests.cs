using System.Numerics;
using SpotCheck.Core;
using Xunit;

namespace SpotCheck.Core.Tests;

/// <summary>Runs the real rule files on a simulated lifter, seen from the side at 20 frames a second.</summary>
public sealed class ExerciseRulesTests
{
    private const int FrameMs = 50;

    [Fact]
    public void Good_deadlifts_count_without_cues()
    {
        SetResult set = Run("romanian_deadlift", Reps(5, 0, 1).Select(u => Hinge(3 + (62 * u), 1 + (19 * u), 0)));
        Assert.Equal(5, set.Reps.Count);
        Assert.Empty(set.Cues);
    }

    [Fact]
    public void Deadlifts_still_count_when_standing_looks_bent()
    {
        // Cameras rarely see a standing lifter as fully straight.
        SetResult set = Run("romanian_deadlift", Reps(5, 0, 1).Select(u => Hinge(3 + (62 * u), 11 + (19 * u), 10)));
        Assert.Equal(5, set.Reps.Count);
        Assert.Empty(set.Cues);
    }

    [Fact]
    public void A_shallow_deadlift_counts_and_asks_for_more()
    {
        SetResult set = Run("romanian_deadlift", Reps(5, 0, 1).Select(u => Hinge(3 + (42 * u), 1 + (15 * u), 0)));
        Assert.Equal(5, set.Reps.Count);
        Assert.All(set.Cues, c => Assert.Equal("shallow_hinge", c));
        Assert.NotEmpty(set.Cues);
    }

    [Fact]
    public void Standing_with_the_bar_is_not_a_deadlift()
    {
        SetResult set = Run("romanian_deadlift", Enumerable.Repeat(Hinge(3, 1, 0), 200));
        Assert.Empty(set.Reps);
        Assert.Empty(set.Cues);
    }

    [Theory]
    [InlineData(115)]
    [InlineData(95)]
    [InlineData(55)]
    public void Partial_and_full_pull_ups_all_count_and_keep_their_height(float tightestElbow)
    {
        SetResult set = Run("pull_up", Reps(5, 170, tightestElbow).Select(Pull));
        Assert.Equal(5, set.Reps.Count);
        Assert.All(set.Reps, r => Assert.Equal(tightestElbow, r.MinAngle, 1f));
    }

    [Fact]
    public void Pull_up_cues_encourage_and_never_scold()
    {
        Assert.Equal(["lower_slowly"], Run("pull_up", Reps(5, 170, 100).Select(Pull)).Cues.Distinct());
        Assert.Equal(["strong_height"], Run("pull_up", Reps(5, 170, 55).Select(Pull)).Cues.Distinct());
        Assert.All(Load("pull_up").FormRules, r => Assert.Equal(RuleSeverity.Info, r.Severity));
    }

    [Theory]
    [InlineData("romanian_deadlift")]
    [InlineData("pull_up")]
    public void Lowering_and_lifting_are_timed_separately(string id)
    {
        // Lowers for 3 seconds and lifts for 1. The time spent close to standing or hanging isn't part of a rep.
        IEnumerable<Vector3[]> frames = id == "pull_up"
            ? Reps(4, 170, 70, thereMs: 1000, backMs: 3000).Select(Pull)
            : Reps(4, 0, 1, thereMs: 3000, backMs: 1000).Select(u => Hinge(3 + (62 * u), 1 + (19 * u), 0));
        SetResult set = Run(id, frames);
        Assert.Equal(4, set.Reps.Count);
        Assert.All(set.Reps, r => Assert.InRange(r.EccentricMs, 1400, 3100));
        Assert.All(set.Reps, r => Assert.InRange(r.ConcentricMs, 400, 1100));
    }

    [Fact]
    public void Hanging_from_the_bar_is_not_a_pull_up()
    {
        SetResult set = Run("pull_up", Enumerable.Repeat(Pull(168), 200));
        Assert.Empty(set.Reps);
        Assert.Empty(set.Cues);
    }

    [Fact]
    public void Every_rule_file_loads_and_can_run_a_set()
    {
        string directory = FindExercises();
        ExerciseCatalog catalog = new();
        ExerciseReloadResult result = catalog.ReloadFromDirectory(directory);
        Assert.Empty(result.Errors);
        foreach (string id in catalog.ExerciseIds)
        {
            Assert.True(File.Exists(Path.Combine(directory, $"{id}.json")));
            ExerciseDefinition exercise = Load(id);
            Assert.All(exercise.RequiredJoints, j => PoseLandmarks.GetIndex(j));
            Dictionary<string, float> metrics = ExerciseMetricEvaluator.Evaluate(exercise, Hinge(3, 1, 0));
            Assert.Contains(exercise.RepCycle!.Driver, metrics.Keys);
            Assert.All(exercise.FormRules, r => Assert.Contains(r.Metric, metrics.Keys));
        }
    }

    private static SetResult Run(string id, IEnumerable<Vector3[]> frames)
    {
        ExerciseDefinition exercise = Load(id);
        RepStateMachine machine = new(exercise);
        SetResult set = new([], []);
        int time = 0;
        foreach (Vector3[] frame in frames)
        {
            RepStepResult step = machine.Update(time, ExerciseMetricEvaluator.Evaluate(exercise, frame), CameraAngle.Side);
            set.Cues.AddRange(step.Cues.Select(c => c.RuleId));
            if (step.CompletedRep is { } rep)
            {
                set.Reps.Add(rep);
            }
            time += FrameMs;
        }
        return set;
    }

    /// <summary>Goes from one value to the other and back for each rep, with a second of rest around them.</summary>
    private static IEnumerable<float> Reps(int count, float rest, float turn, int thereMs = 1500, int backMs = 1500)
    {
        const int RestFrames = 1000 / FrameMs;
        int there = thereMs / FrameMs;
        int back = backMs / FrameMs;
        IEnumerable<float> pause = Enumerable.Repeat(rest, RestFrames);
        IEnumerable<float> rep = [.. Enumerable.Range(1, there).Select(i => At((float)i / there)), .. Enumerable.Range(1, back).Select(i => At(1 - ((float)i / back))), .. pause];
        return pause.Concat(Enumerable.Repeat(rep, count).SelectMany(r => r));

        float At(float share) => rest + ((turn - rest) * (1 - MathF.Cos(MathF.PI * share)) / 2);
    }

    /// <summary>Someone standing, with their torso leaning forward, thighs back and shins forward by these angles.</summary>
    private static Vector3[] Hinge(float torso, float thigh, float shin)
    {
        Vector2 knee = 0.42f * Toward(shin);
        Vector2 hip = knee + (0.42f * Toward(-thigh));
        Vector2 shoulder = hip + (0.5f * Toward(torso));
        return Body(("ankle", Vector2.Zero), ("knee", knee), ("hip", hip), ("shoulder", shoulder));
    }

    /// <summary>Someone hanging from a bar with their elbows at this angle.</summary>
    private static Vector3[] Pull(float elbowAngle)
    {
        float bend = (180 - elbowAngle) / 2;
        Vector2 elbow = -0.26f * Toward(bend);
        Vector2 shoulder = elbow - (0.28f * Toward(-bend));
        Vector2 hip = shoulder - (0.5f * Toward(-10));
        return Body(("wrist", Vector2.Zero), ("elbow", elbow), ("shoulder", shoulder), ("hip", hip));
    }

    /// <summary>0° is straight up and 90° is forward. Up is negative, as in the camera's landmarks.</summary>
    private static Vector2 Toward(float degrees)
    {
        (float sin, float cos) = MathF.SinCos(degrees * MathF.PI / 180);
        return new(sin, -cos);
    }

    private static Vector3[] Body(params (string Joint, Vector2 At)[] joints)
    {
        Vector3[] landmarks = new Vector3[33];
        foreach ((string joint, Vector2 at) in joints)
        {
            (int left, int right) = PoseLandmarks.GetPair(joint);
            landmarks[left] = new(at, 0.15f);
            landmarks[right] = new(at, -0.15f);
        }
        return landmarks;
    }

    private static ExerciseDefinition Load(string id)
    {
        Assert.True(ExerciseCatalog.LoadFromDirectory(FindExercises()).TryGet(id, out ExerciseDefinition exercise));
        return exercise;
    }

    private static string FindExercises()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "exercises");
            if (File.Exists(Path.Combine(path, "back_squat.json")))
            {
                return path;
            }
        }
        throw new DirectoryNotFoundException("Could not find the exercises folder.");
    }

    private sealed record SetResult(List<RepCompletedEvent> Reps, List<string> Cues);
}
