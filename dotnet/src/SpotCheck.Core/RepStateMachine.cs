namespace SpotCheck.Core;

public enum RepPhase
{
    Top,
    Descending,
    Bottom,
    Ascending,
}

public sealed record RepCompletedEvent(
    int RepNumber,
    int EccentricMs,
    int ConcentricMs,
    float MinAngle,
    float MaxAngle,
    IReadOnlyList<string> FormFlags);

public sealed record TriggeredCue(
    string RuleId,
    string CueText,
    string Severity,
    string AudioFocus,
    IReadOnlyList<string> HighlightJoints,
    int RepCount);

public sealed record RepStepResult(
    RepPhase Phase,
    int CompletedRepCount,
    RepCompletedEvent? CompletedRep,
    IReadOnlyList<TriggeredCue> Cues);

/// <summary>
/// Data-driven rep counter and phase-aware form-rule evaluator driven by <see cref="ExerciseDefinition"/>.
/// Uses debounce frames, minimum rep duration, and per-rule cooldowns to prevent jitter and cue spam.
/// </summary>
public sealed class RepStateMachine
{
    private readonly ExerciseDefinition _exercise;
    private readonly RepCycleDefinition _cycle;
    private readonly Dictionary<string, int> _lastCueMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _currentRepFlags = [];

    private RepPhase _phase = RepPhase.Top;
    private int _debounceCount;
    private int _repCount;
    private int _repStartMs;
    private int _bottomReachedMs;
    private float _minAngle = float.MaxValue;
    private float _maxAngle = float.MinValue;
    private bool _bottomEvaluated;

    public RepStateMachine(ExerciseDefinition exercise)
    {
        _exercise = exercise ?? throw new ArgumentNullException(nameof(exercise));
        _cycle = exercise.RepCycle ?? throw new ArgumentException($"Exercise '{exercise.Id}' has no repCycle.", nameof(exercise));
    }

    public RepPhase Phase => _phase;
    public int CompletedReps => _repCount;

    public RepStepResult Update(
        int tsDeltaMs,
        IReadOnlyDictionary<string, float> metrics,
        string activeAngleHint = "any")
    {
        if (!metrics.TryGetValue(_cycle.Driver, out float driverValue))
            return new RepStepResult(_phase, _repCount, null, []);

        var cues = new List<TriggeredCue>();
        RepCompletedEvent? completedRep = null;

        bool isDescendingFirst = string.Equals(_cycle.Direction, "descending_then_ascending", StringComparison.OrdinalIgnoreCase);
        float startEdge = isDescendingFirst ? _cycle.TopThreshold : _cycle.BottomThreshold;
        float turnEdge = isDescendingFirst ? _cycle.BottomThreshold : _cycle.TopThreshold;

        _minAngle = MathF.Min(_minAngle, driverValue);
        _maxAngle = MathF.Max(_maxAngle, driverValue);

        switch (_phase)
        {
            case RepPhase.Top:
                bool started = isDescendingFirst
                    ? driverValue < startEdge
                    : driverValue > startEdge;
                if (AdvanceDebounce(started))
                {
                    _phase = RepPhase.Descending;
                    _repStartMs = tsDeltaMs;
                    _minAngle = driverValue;
                    _maxAngle = driverValue;
                    _bottomEvaluated = false;
                    _currentRepFlags.Clear();
                }
                break;

            case RepPhase.Descending:
                EvaluateRules("descending", tsDeltaMs, metrics, activeAngleHint, cues);

                bool reachedBottom = isDescendingFirst
                    ? driverValue <= turnEdge
                    : driverValue >= turnEdge;
                if (AdvanceDebounce(reachedBottom))
                {
                    _phase = RepPhase.Bottom;
                    _bottomReachedMs = tsDeltaMs;
                }
                break;

            case RepPhase.Bottom:
                bool leavingBottom = isDescendingFirst
                    ? driverValue > turnEdge
                    : driverValue < turnEdge;
                if (AdvanceDebounce(leavingBottom))
                {
                    if (!_bottomEvaluated)
                    {
                        _bottomEvaluated = true;
                        var bottomMetrics = new Dictionary<string, float>(metrics, StringComparer.OrdinalIgnoreCase)
                        {
                            [_cycle.Driver] = isDescendingFirst ? _minAngle : _maxAngle,
                        };
                        EvaluateRules("bottom", tsDeltaMs, bottomMetrics, activeAngleHint, cues);
                    }
                    _phase = RepPhase.Ascending;
                }
                break;

            case RepPhase.Ascending:
                EvaluateRules("ascending", tsDeltaMs, metrics, activeAngleHint, cues);

                bool reachedTop = isDescendingFirst
                    ? driverValue >= startEdge
                    : driverValue <= startEdge;
                if (AdvanceDebounce(reachedTop))
                {
                    int durationMs = tsDeltaMs - _repStartMs;
                    if (durationMs >= _cycle.MinRepDurationMs)
                    {
                        _repCount++;
                        completedRep = new RepCompletedEvent(
                            _repCount,
                            EccentricMs: Math.Max(0, _bottomReachedMs - _repStartMs),
                            ConcentricMs: Math.Max(0, tsDeltaMs - _bottomReachedMs),
                            MinAngle: _minAngle,
                            MaxAngle: _maxAngle,
                            FormFlags: _currentRepFlags.ToArray());
                    }

                    _phase = RepPhase.Top;
                    _minAngle = driverValue;
                    _maxAngle = driverValue;
                    _currentRepFlags.Clear();
                }
                break;
        }

        EvaluateRules("always", tsDeltaMs, metrics, activeAngleHint, cues);
        return new RepStepResult(_phase, _repCount, completedRep, cues);
    }

    private bool AdvanceDebounce(bool condition)
    {
        if (condition)
        {
            _debounceCount++;
            if (_debounceCount >= _cycle.DebounceFrames)
            {
                _debounceCount = 0;
                return true;
            }
            return false;
        }

        _debounceCount = 0;
        return false;
    }

    private void EvaluateRules(
        string phaseName,
        int tsDeltaMs,
        IReadOnlyDictionary<string, float> metrics,
        string activeAngleHint,
        List<TriggeredCue> cues)
    {
        foreach (FormRuleDefinition rule in _exercise.FormRules)
        {
            if (!string.Equals(rule.Phase, phaseName, StringComparison.OrdinalIgnoreCase))
                continue;

            bool angleMatches =
                string.Equals(rule.PreferredAngle, "any", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(activeAngleHint, "any", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rule.PreferredAngle, activeAngleHint, StringComparison.OrdinalIgnoreCase);
            if (!angleMatches)
                continue;

            if (!metrics.TryGetValue(rule.Metric, out float value))
                continue;

            if (!RuleMatches(value, rule.Condition, rule.Threshold))
                continue;

            if (_lastCueMs.TryGetValue(rule.Id, out int lastMs) && tsDeltaMs - lastMs < rule.CooldownMs)
                continue;

            _lastCueMs[rule.Id] = tsDeltaMs;
            if (!_currentRepFlags.Contains(rule.Id, StringComparer.OrdinalIgnoreCase))
                _currentRepFlags.Add(rule.Id);

            cues.Add(new TriggeredCue(
                rule.Id,
                rule.CueText,
                rule.Severity,
                rule.AudioFocus,
                rule.HighlightJoints,
                _repCount));
        }
    }

    private static bool RuleMatches(float value, string condition, float threshold) =>
        condition.ToLowerInvariant() switch
        {
            "gt" => value > threshold,
            "gte" => value >= threshold,
            "lt" => value < threshold,
            "lte" => value <= threshold,
            "abs_gt" => MathF.Abs(value) > threshold,
            _ => false,
        };
}
