using System.Text.Json.Serialization;

namespace SpotCheck.Core;

[JsonConverter(typeof(JsonStringEnumConverter<TrackingMode>))]
public enum TrackingMode
{
    [JsonStringEnumMemberName("reps")] Reps,
    [JsonStringEnumMemberName("duration")] Duration,
    [JsonStringEnumMemberName("cardio")] Cardio,
}

[JsonConverter(typeof(JsonStringEnumConverter<MetricFunction>))]
public enum MetricFunction
{
    [JsonStringEnumMemberName("angle3pt")] Angle3Pt,
    [JsonStringEnumMemberName("angleToVertical")] AngleToVertical,
    [JsonStringEnumMemberName("lateralOffset")] LateralOffset,
    [JsonStringEnumMemberName("symmetryDelta")] SymmetryDelta,
}

[JsonConverter(typeof(JsonStringEnumConverter<MetricSide>))]
public enum MetricSide
{
    [JsonStringEnumMemberName("avg")] Avg,
    [JsonStringEnumMemberName("left")] Left,
    [JsonStringEnumMemberName("right")] Right,
    [JsonStringEnumMemberName("worst")] Worst,
    [JsonStringEnumMemberName("max")] Max,
    [JsonStringEnumMemberName("min")] Min,
}

[JsonConverter(typeof(JsonStringEnumConverter<RepDirection>))]
public enum RepDirection
{
    [JsonStringEnumMemberName("descending_then_ascending")] DescendingThenAscending,
    [JsonStringEnumMemberName("ascending_then_descending")] AscendingThenDescending,
}

[JsonConverter(typeof(JsonStringEnumConverter<RulePhase>))]
public enum RulePhase
{
    [JsonStringEnumMemberName("top")] Top,
    [JsonStringEnumMemberName("descending")] Descending,
    [JsonStringEnumMemberName("bottom")] Bottom,
    [JsonStringEnumMemberName("ascending")] Ascending,
    [JsonStringEnumMemberName("always")] Always,
}

[JsonConverter(typeof(JsonStringEnumConverter<CameraAngle>))]
public enum CameraAngle
{
    [JsonStringEnumMemberName("any")] Any,
    [JsonStringEnumMemberName("front")] Front,
    [JsonStringEnumMemberName("side")] Side,
    [JsonStringEnumMemberName("back")] Back,
}

[JsonConverter(typeof(JsonStringEnumConverter<RuleCondition>))]
public enum RuleCondition
{
    [JsonStringEnumMemberName("gt")] GreaterThan,
    [JsonStringEnumMemberName("gte")] GreaterThanOrEqual,
    [JsonStringEnumMemberName("lt")] LessThan,
    [JsonStringEnumMemberName("lte")] LessThanOrEqual,
    [JsonStringEnumMemberName("abs_gt")] AbsoluteGreaterThan,
}

[JsonConverter(typeof(JsonStringEnumConverter<RuleSeverity>))]
public enum RuleSeverity
{
    [JsonStringEnumMemberName("info")] Info,
    [JsonStringEnumMemberName("warn")] Warn,
    [JsonStringEnumMemberName("stop")] Stop,
}

[JsonConverter(typeof(JsonStringEnumConverter<RuleAudioFocus>))]
public enum RuleAudioFocus
{
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("duck")] Duck,
    [JsonStringEnumMemberName("pause")] Pause,
}

public sealed record ExerciseDefinition
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public TrackingMode TrackingMode { get; init; } = TrackingMode.Reps;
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
    public MetricFunction Fn { get; init; }
    public IReadOnlyList<string> Joints { get; init; } = [];
    public MetricSide Side { get; init; } = MetricSide.Avg;
    public string? Metric { get; init; }
}

public sealed record RepCycleDefinition
{
    public required string Driver { get; init; }
    public RepDirection Direction { get; init; } = RepDirection.DescendingThenAscending;
    public float TopThreshold { get; init; }
    public float BottomThreshold { get; init; }

    /// <summary>The rep starts with the lift, as in a pull-up, rather than with lowering the weight, as in a squat.</summary>
    public bool ConcentricFirst { get; init; }

    public int DebounceFrames { get; init; } = 3;
    public int MinRepDurationMs { get; init; } = 800;
}

public sealed record FormRuleDefinition
{
    public required string Id { get; init; }
    public required string Metric { get; init; }
    public RulePhase Phase { get; init; } = RulePhase.Always;
    public CameraAngle PreferredAngle { get; init; } = CameraAngle.Any;
    public RuleCondition Condition { get; init; }
    public float Threshold { get; init; }
    public RuleSeverity Severity { get; init; } = RuleSeverity.Warn;
    public required string CueText { get; init; }
    public RuleAudioFocus AudioFocus { get; init; } = RuleAudioFocus.Duck;
    public IReadOnlyList<string> HighlightJoints { get; init; } = [];
    public int CooldownMs { get; init; } = 2500;
}
