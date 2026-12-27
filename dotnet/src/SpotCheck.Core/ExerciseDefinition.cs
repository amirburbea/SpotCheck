namespace SpotCheck.Core;

public sealed record ExerciseDefinition
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string TrackingMode { get; init; } = "reps"; // "reps" | "duration" | "cardio"
    public string MovementPattern { get; init; } = string.Empty;
    public IReadOnlyList<string> RequiredEquipment { get; init; } = [];
    public string? SubstituteGroup { get; init; }
    public IReadOnlyList<string> RequiredJoints { get; init; } = [];
    public IReadOnlyDictionary<string, MetricDefinition> Metrics { get; init; } =
        new Dictionary<string, MetricDefinition>(StringComparer.OrdinalIgnoreCase);
    public RepCycleDefinition? RepCycle { get; init; }
    public IReadOnlyList<FormRuleDefinition> FormRules { get; init; } = [];
}

public sealed record MetricDefinition
{
    public required string Fn { get; init; }
    public IReadOnlyList<string> Joints { get; init; } = [];
    public string Side { get; init; } = "avg";
    public string? Metric { get; init; }
}

public sealed record RepCycleDefinition
{
    public required string Driver { get; init; }
    public string Direction { get; init; } = "descending_then_ascending";
    public float TopThreshold { get; init; }
    public float BottomThreshold { get; init; }
    public int DebounceFrames { get; init; } = 3;
    public int MinRepDurationMs { get; init; } = 800;
}

public sealed record FormRuleDefinition
{
    public required string Id { get; init; }
    public required string Metric { get; init; }
    public required string Phase { get; init; }
    public string PreferredAngle { get; init; } = "any";
    public required string Condition { get; init; }
    public float Threshold { get; init; }
    public string Severity { get; init; } = "warn";
    public required string CueText { get; init; }
    public string AudioFocus { get; init; } = "duck";
    public IReadOnlyList<string> HighlightJoints { get; init; } = [];
    public int CooldownMs { get; init; } = 2500;
}
