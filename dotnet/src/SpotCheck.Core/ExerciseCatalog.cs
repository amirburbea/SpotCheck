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

    private Dictionary<string, ExerciseDefinition> _exercises = [with(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyCollection<string> ExerciseIds => Volatile.Read(ref this._exercises).Keys;

    public bool TryGet(string exerciseId, out ExerciseDefinition exercise) =>
        Volatile.Read(ref this._exercises).TryGetValue(exerciseId, out exercise!);

    public void Add(ExerciseDefinition exercise)
    {
        Dictionary<string, ExerciseDefinition> copy = new(Volatile.Read(ref this._exercises), StringComparer.OrdinalIgnoreCase)
        {
            [exercise.Id] = exercise,
        };
        Volatile.Write(ref this._exercises, copy);
    }

    public ExerciseReloadResult ReloadFromDirectory(string directoryPath)
    {
        List<string> errors = [];
        if (!Directory.Exists(directoryPath))
        {
            return new ExerciseReloadResult(Volatile.Read(ref this._exercises).Count, errors);
        }

        Dictionary<string, ExerciseDefinition> current = Volatile.Read(ref this._exercises);
        Dictionary<string, ExerciseDefinition> next = [with(StringComparer.OrdinalIgnoreCase)];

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
                {
                    next[previous.Id] = previous;
                }
            }
        }

        // Only swap atomically if we didn't wipe out everything due to transient errors.
        if (next.Count > 0 || errors.Count == 0)
        {
            Volatile.Write(ref this._exercises, next);
        }

        return new ExerciseReloadResult(Volatile.Read(ref this._exercises).Count, errors);
    }

    public static ExerciseCatalog LoadFromDirectory(string directoryPath)
    {
        ExerciseCatalog catalog = new();
        catalog.ReloadFromDirectory(directoryPath);
        return catalog;
    }

    private static string ReadWithBriefRetry(string filePath)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader = new(stream);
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
        Dictionary<string, float> results = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, (float Left, float Right)> perSideValues = [with(StringComparer.OrdinalIgnoreCase)];

        // Pass 1: geometric primitives
        foreach ((string name, MetricDefinition def) in exercise.Metrics)
        {
            switch (def.Fn)
            {
                case MetricFunction.Angle3Pt when def.Joints.Count == 3:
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
                case MetricFunction.AngleToVertical when def.Joints.Count == 2:
                {
                    (int l0, int r0) = PoseLandmarks.GetPair(def.Joints[0]);
                    (int l1, int r1) = PoseLandmarks.GetPair(def.Joints[1]);

                    float left = FormMath.AngleToVertical(worldLandmarks[l0], worldLandmarks[l1]);
                    float right = FormMath.AngleToVertical(worldLandmarks[r0], worldLandmarks[r1]);
                    perSideValues[name] = (left, right);
                    results[name] = CombineSides(left, right, def.Side);
                    break;
                }
                case MetricFunction.LateralOffset when def.Joints.Count == 3:
                {
                    (int l0, int r0) = PoseLandmarks.GetPair(def.Joints[0]);
                    (int l1, int r1) = PoseLandmarks.GetPair(def.Joints[1]);
                    (int l2, int r2) = PoseLandmarks.GetPair(def.Joints[2]);

                    // Signed medial (inward) deviation along the lifter's own hip/outer-joint lateral axis.
                    // Positive = collapsing inward toward midline (valgus); negative = tracking outward.
                    Vector3 hipSpan = worldLandmarks[l0] - worldLandmarks[r0];
                    float spanLen = hipSpan.Length();
                    if (spanLen <= 1e-6f)
                    {
                        perSideValues[name] = (0f, 0f);
                        results[name] = 0f;
                        break;
                    }

                    Vector3 lateralAxis = hipSpan / spanLen; // points from right -> left
                    Vector3 leftMid = (worldLandmarks[l0] + worldLandmarks[l2]) * 0.5f;
                    Vector3 rightMid = (worldLandmarks[r0] + worldLandmarks[r2]) * 0.5f;

                    // Left side is +lateralAxis from midline, so inward = (leftMid - leftKnee) · lateralAxis.
                    // Right side is -lateralAxis from midline, so inward = (rightKnee - rightMid) · lateralAxis.
                    float left = Vector3.Dot(leftMid - worldLandmarks[l1], lateralAxis);
                    float right = Vector3.Dot(worldLandmarks[r1] - rightMid, lateralAxis);
                    perSideValues[name] = (left, right);
                    results[name] = CombineSides(left, right, def.Side);
                    break;
                }
            }
        }

        // Pass 2: derived metrics (e.g. symmetryDelta)
        foreach ((string name, MetricDefinition def) in exercise.Metrics)
        {
            if (def.Fn == MetricFunction.SymmetryDelta &&
                def.Metric is not null &&
                perSideValues.TryGetValue(def.Metric, out (float Left, float Right) pair))
            {
                results[name] = MathF.Abs(pair.Left - pair.Right);
            }
        }

        return results;
    }

    private static float CombineSides(float left, float right, MetricSide side) =>
        side switch
        {
            MetricSide.Left => left,
            MetricSide.Right => right,
            MetricSide.Worst or MetricSide.Max => MathF.Max(left, right),
            MetricSide.Min => MathF.Min(left, right),
            _ => (left + right) * 0.5f,
        };
}
