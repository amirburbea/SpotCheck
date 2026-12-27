using System.Numerics;
using System.Text.Json;

namespace SpotCheck.Core;

public sealed record ExerciseReloadResult(
    int LoadedCount,
    IReadOnlyList<string> Errors);

public sealed class ExerciseCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private Dictionary<string, ExerciseDefinition> _exercises = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> ExerciseIds => Volatile.Read(ref _exercises).Keys;

    public bool TryGet(string exerciseId, out ExerciseDefinition exercise) =>
        Volatile.Read(ref _exercises).TryGetValue(exerciseId, out exercise!);

    public void Add(ExerciseDefinition exercise)
    {
        var copy = new Dictionary<string, ExerciseDefinition>(Volatile.Read(ref _exercises), StringComparer.OrdinalIgnoreCase)
        {
            [exercise.Id] = exercise,
        };
        Volatile.Write(ref _exercises, copy);
    }

    public ExerciseReloadResult ReloadFromDirectory(string directoryPath)
    {
        var errors = new List<string>();
        if (!Directory.Exists(directoryPath))
            return new ExerciseReloadResult(Volatile.Read(ref _exercises).Count, errors);

        Dictionary<string, ExerciseDefinition> current = Volatile.Read(ref _exercises);
        var next = new Dictionary<string, ExerciseDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in Directory.EnumerateFiles(directoryPath, "*.json"))
        {
            try
            {
                string json = ReadWithBriefRetry(file);
                ExerciseDefinition? def = JsonSerializer.Deserialize<ExerciseDefinition>(json, JsonOptions);
                if (def is null || string.IsNullOrWhiteSpace(def.Id))
                {
                    errors.Add($"{Path.GetFileName(file)}: missing required 'id'.");
                    continue;
                }
                next[def.Id] = def;
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                // Preserve previous known-good definition for this file if we had one by stem.
                string stem = Path.GetFileNameWithoutExtension(file);
                if (current.TryGetValue(stem, out ExerciseDefinition? previous))
                    next[previous.Id] = previous;
            }
        }

        // Only swap atomically if we didn't wipe out everything due to transient errors.
        if (next.Count > 0 || errors.Count == 0)
            Volatile.Write(ref _exercises, next);

        return new ExerciseReloadResult(Volatile.Read(ref _exercises).Count, errors);
    }

    public static ExerciseCatalog LoadFromDirectory(string directoryPath)
    {
        var catalog = new ExerciseCatalog();
        catalog.ReloadFromDirectory(directoryPath);
        return catalog;
    }

    private static string ReadWithBriefRetry(string filePath)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
        }

        return File.ReadAllText(filePath);
    }
}

/// <summary>
/// Evaluates data-driven <see cref="MetricDefinition"/> entries against canonical 3D world landmarks.
/// </summary>
public static class ExerciseMetricEvaluator
{
    public static Dictionary<string, float> Evaluate(ExerciseDefinition exercise, Vector3[] worldLandmarks)
    {
        var results = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var perSideValues = new Dictionary<string, (float Left, float Right)>(StringComparer.OrdinalIgnoreCase);

        // Pass 1: geometric primitives
        foreach ((string name, MetricDefinition def) in exercise.Metrics)
        {
            switch (def.Fn.ToLowerInvariant())
            {
                case "angle3pt" when def.Joints.Count == 3:
                {
                    (int l0, int r0) = PoseLandmarks.GetPair(def.Joints[0]);
                    (int l1, int r1) = PoseLandmarks.GetPair(def.Joints[1]);
                    (int l2, int r2) = PoseLandmarks.GetPair(def.Joints[2]);

                    float left = FormMath.Angle3Pt(worldLandmarks[l0], worldLandmarks[l1], worldLandmarks[l2]);
                    float right = FormMath.Angle3Pt(worldLandmarks[r0], worldLandmarks[r1], worldLandmarks[r2]);
                    perSideValues[name] = (left, right);
                    results[name] = CombineSides(left, right, def.Side);
                    break;
                }
                case "angletovertical" when def.Joints.Count == 2:
                {
                    (int l0, int r0) = PoseLandmarks.GetPair(def.Joints[0]);
                    (int l1, int r1) = PoseLandmarks.GetPair(def.Joints[1]);

                    float left = FormMath.AngleToVertical(worldLandmarks[l0], worldLandmarks[l1]);
                    float right = FormMath.AngleToVertical(worldLandmarks[r0], worldLandmarks[r1]);
                    perSideValues[name] = (left, right);
                    results[name] = CombineSides(left, right, def.Side);
                    break;
                }
                case "lateraloffset" when def.Joints.Count == 3:
                {
                    (int l0, int r0) = PoseLandmarks.GetPair(def.Joints[0]);
                    (int l1, int r1) = PoseLandmarks.GetPair(def.Joints[1]);
                    (int l2, int r2) = PoseLandmarks.GetPair(def.Joints[2]);

                    // Horizontal (X) medial deviation of the middle joint from the line between outer joints.
                    float leftMidX = (worldLandmarks[l0].X + worldLandmarks[l2].X) * 0.5f;
                    float rightMidX = (worldLandmarks[r0].X + worldLandmarks[r2].X) * 0.5f;
                    float left = MathF.Abs(worldLandmarks[l1].X - leftMidX);
                    float right = MathF.Abs(worldLandmarks[r1].X - rightMidX);
                    perSideValues[name] = (left, right);
                    results[name] = CombineSides(left, right, def.Side);
                    break;
                }
            }
        }

        // Pass 2: derived metrics (e.g. symmetryDelta)
        foreach ((string name, MetricDefinition def) in exercise.Metrics)
        {
            if (string.Equals(def.Fn, "symmetryDelta", StringComparison.OrdinalIgnoreCase) &&
                def.Metric is not null &&
                perSideValues.TryGetValue(def.Metric, out (float Left, float Right) pair))
            {
                results[name] = MathF.Abs(pair.Left - pair.Right);
            }
        }

        return results;
    }

    private static float CombineSides(float left, float right, string side) =>
        side.ToLowerInvariant() switch
        {
            "left" => left,
            "right" => right,
            "worst" or "max" => MathF.Max(left, right),
            "min" => MathF.Min(left, right),
            _ => (left + right) * 0.5f,
        };
}
