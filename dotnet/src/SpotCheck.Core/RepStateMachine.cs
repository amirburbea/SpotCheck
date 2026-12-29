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
    RuleSeverity Severity,
    RuleAudioFocus AudioFocus,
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
public sealed class RepStateMachine(ExerciseDefinition exercise)
{
    /// <summary>Oldest a camera's view may be, relative to the rep-counting camera, and still judge form.</summary>
    private const int MaxViewAgeMs = 500;

    private sealed class AngleView
    {
        public required IReadOnlyDictionary<string, float> Metrics { get; set; }
        public int TsDeltaMs { get; set; }
        public float MinDriver { get; set; }
        public float MaxDriver { get; set; }
    }

    private readonly ExerciseDefinition _exercise = exercise ?? throw new ArgumentNullException(nameof(exercise));
    private readonly RepCycleDefinition _cycle = exercise.RepCycle ?? throw new ArgumentException($"Exercise '{exercise.Id}' has no repCycle.", nameof(exercise));
    private readonly Dictionary<string, int> _lastCueMs = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly List<string> _currentRepFlags = [];
    private readonly Dictionary<CameraAngle, AngleView> _views = [];

    private RepPhase _phase = RepPhase.Top;
    private int _debounceCount;
    private int _repCount;
    private int _repStartMs;

    /// <summary>When the driver was at its extreme, which is where lowering turns into lifting or the other way round.</summary>
    private int _turnedAtMs;

    private float _minAngle = float.MaxValue;
    private float _maxAngle = float.MinValue;
    private bool _bottomEvaluated;

    public RepPhase Phase => this._phase;
    public int CompletedReps => this._repCount;

    /// <summary>
    /// Records what a camera at a known angle sees, so rules preferring that angle can use it
    /// even while a different camera is counting reps.
    /// </summary>
    public void ObserveView(int tsDeltaMs, IReadOnlyDictionary<string, float> metrics, CameraAngle angle)
    {
        if (angle == CameraAngle.Any || !metrics.TryGetValue(this._cycle.Driver, out float driverValue))
        {
            return;
        }
        if (!this._views.TryGetValue(angle, out AngleView? view))
        {
            view = new AngleView { Metrics = metrics, MinDriver = driverValue, MaxDriver = driverValue };
            this._views[angle] = view;
        }
        view.Metrics = metrics;
        view.TsDeltaMs = tsDeltaMs;
        view.MinDriver = MathF.Min(view.MinDriver, driverValue);
        view.MaxDriver = MathF.Max(view.MaxDriver, driverValue);
    }

    public RepStepResult Update(
        int tsDeltaMs,
        IReadOnlyDictionary<string, float> metrics,
        CameraAngle activeAngleHint = CameraAngle.Any)
    {
        if (!metrics.TryGetValue(this._cycle.Driver, out float driverValue))
        {
            return new RepStepResult(this._phase, this._repCount, null, []);
        }
        List<TriggeredCue> cues = [];
        RepCompletedEvent? completedRep = null;
        bool isDescendingFirst = this._cycle.Direction == RepDirection.DescendingThenAscending;
        float startEdge = isDescendingFirst ? this._cycle.TopThreshold : this._cycle.BottomThreshold;
        float turnEdge = isDescendingFirst ? this._cycle.BottomThreshold : this._cycle.TopThreshold;
        if (isDescendingFirst ? driverValue < this._minAngle : driverValue > this._maxAngle)
        {
            this._turnedAtMs = tsDeltaMs;
        }
        this._minAngle = MathF.Min(this._minAngle, driverValue);
        this._maxAngle = MathF.Max(this._maxAngle, driverValue);
        switch (this._phase)
        {
            case RepPhase.Top:
                bool started = isDescendingFirst
                    ? driverValue < startEdge
                    : driverValue > startEdge;
                if (this.AdvanceDebounce(started))
                {
                    this._phase = RepPhase.Descending;
                    this._repStartMs = tsDeltaMs;
                    this._turnedAtMs = tsDeltaMs;
                    this._minAngle = driverValue;
                    this._maxAngle = driverValue;
                    this._bottomEvaluated = false;
                    this._currentRepFlags.Clear();
                    this.ResetViewExtremes();
                }
                break;
            case RepPhase.Descending:
                this.EvaluateRules(RulePhase.Descending, tsDeltaMs, metrics, activeAngleHint, cues);
                bool reachedBottom = isDescendingFirst
                    ? driverValue <= turnEdge
                    : driverValue >= turnEdge;
                if (this.AdvanceDebounce(reachedBottom))
                {
                    this._phase = RepPhase.Bottom;
                }
                break;
            case RepPhase.Bottom:
                bool leavingBottom = isDescendingFirst
                    ? driverValue > turnEdge
                    : driverValue < turnEdge;
                if (this.AdvanceDebounce(leavingBottom))
                {
                    if (!this._bottomEvaluated)
                    {
                        this._bottomEvaluated = true;
                        Dictionary<string, float> bottomMetrics = new(metrics, StringComparer.OrdinalIgnoreCase)
                        {
                            [this._cycle.Driver] = isDescendingFirst ? this._minAngle : this._maxAngle,
                        };
                        this.EvaluateRules(RulePhase.Bottom, tsDeltaMs, bottomMetrics, activeAngleHint, cues);
                    }
                    this._phase = RepPhase.Ascending;
                }
                break;
            case RepPhase.Ascending:
                this.EvaluateRules(RulePhase.Ascending, tsDeltaMs, metrics, activeAngleHint, cues);
                bool reachedTop = isDescendingFirst
                    ? driverValue >= startEdge
                    : driverValue <= startEdge;
                if (this.AdvanceDebounce(reachedTop))
                {
                    int durationMs = tsDeltaMs - this._repStartMs;
                    if (durationMs >= this._cycle.MinRepDurationMs)
                    {
                        this._repCount++;
                        int firstHalfMs = Math.Max(0, this._turnedAtMs - this._repStartMs);
                        int secondHalfMs = Math.Max(0, tsDeltaMs - this._turnedAtMs);
                        completedRep = new RepCompletedEvent(
                            this._repCount,
                            EccentricMs: this._cycle.ConcentricFirst ? secondHalfMs : firstHalfMs,
                            ConcentricMs: this._cycle.ConcentricFirst ? firstHalfMs : secondHalfMs,
                            MinAngle: this._minAngle,
                            MaxAngle: this._maxAngle,
                            FormFlags: [.. this._currentRepFlags]);
                    }
                    this._phase = RepPhase.Top;
                    this._minAngle = driverValue;
                    this._maxAngle = driverValue;
                    this._currentRepFlags.Clear();
                }
                break;
        }
        this.EvaluateRules(RulePhase.Always, tsDeltaMs, metrics, activeAngleHint, cues);
        return new RepStepResult(this._phase, this._repCount, completedRep, cues);
    }

    private void ResetViewExtremes()
    {
        foreach (AngleView view in this._views.Values)
        {
            float current = view.Metrics[this._cycle.Driver];
            view.MinDriver = current;
            view.MaxDriver = current;
        }
    }

    /// <summary>
    /// Picks the metrics a rule should judge: the active camera when its angle suits the rule,
    /// otherwise a recent view from a camera that has the preferred angle.
    /// </summary>
    private IReadOnlyDictionary<string, float>? SelectMetrics(
        FormRuleDefinition rule,
        int tsDeltaMs,
        IReadOnlyDictionary<string, float> activeMetrics,
        CameraAngle activeAngleHint)
    {
        if (rule.PreferredAngle == CameraAngle.Any ||
            activeAngleHint == CameraAngle.Any ||
            rule.PreferredAngle == activeAngleHint)
        {
            return activeMetrics;
        }
        if (!this._views.TryGetValue(rule.PreferredAngle, out AngleView? view) ||
            Math.Abs((long)tsDeltaMs - view.TsDeltaMs) > MaxViewAgeMs)
        {
            return null;
        }
        if (rule.Phase != RulePhase.Bottom)
        {
            return view.Metrics;
        }
        return new Dictionary<string, float>(view.Metrics, StringComparer.OrdinalIgnoreCase)
        {
            [this._cycle.Driver] = this._cycle.Direction == RepDirection.DescendingThenAscending
                ? view.MinDriver
                : view.MaxDriver,
        };
    }

    private bool AdvanceDebounce(bool condition)
    {
        if (condition)
        {
            this._debounceCount++;
            if (this._debounceCount >= this._cycle.DebounceFrames)
            {
                this._debounceCount = 0;
                return true;
            }
            return false;
        }
        this._debounceCount = 0;
        return false;
    }

    private void EvaluateRules(
        RulePhase phase,
        int tsDeltaMs,
        IReadOnlyDictionary<string, float> metrics,
        CameraAngle activeAngleHint,
        List<TriggeredCue> cues)
    {
        foreach (FormRuleDefinition rule in this._exercise.FormRules)
        {
            if (rule.Phase != phase)
            {
                continue;
            }
            IReadOnlyDictionary<string, float>? ruleMetrics = this.SelectMetrics(rule, tsDeltaMs, metrics, activeAngleHint);
            if (ruleMetrics is null)
            {
                continue;
            }
            if (!ruleMetrics.TryGetValue(rule.Metric, out float value))
            {
                continue;
            }
            if (!RuleMatches(value, rule.Condition, rule.Threshold))
            {
                continue;
            }
            if (this._lastCueMs.TryGetValue(rule.Id, out int lastMs) && tsDeltaMs - lastMs < rule.CooldownMs)
            {
                continue;
            }
            this._lastCueMs[rule.Id] = tsDeltaMs;
            if (!this._currentRepFlags.Contains(rule.Id, StringComparer.OrdinalIgnoreCase))
            {
                this._currentRepFlags.Add(rule.Id);
            }
            cues.Add(new TriggeredCue(
                rule.Id,
                rule.CueText,
                rule.Severity,
                rule.AudioFocus,
                rule.HighlightJoints,
                this._repCount));
        }
    }

    private static bool RuleMatches(float value, RuleCondition condition, float threshold) =>
        condition switch
        {
            RuleCondition.GreaterThan => value > threshold,
            RuleCondition.GreaterThanOrEqual => value >= threshold,
            RuleCondition.LessThan => value < threshold,
            RuleCondition.LessThanOrEqual => value <= threshold,
            RuleCondition.AbsoluteGreaterThan => MathF.Abs(value) > threshold,
            _ => false,
        };
}
