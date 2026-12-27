namespace SpotCheck.Core;

/// <summary>
/// Isolated per-user in-memory workout state so the Brain safely handles multiple concurrent lifters.
/// </summary>
public sealed class WorkoutSessionContext(Guid userId, Guid? gymId = null)
{
    public Guid UserId { get; } = userId;
    public Guid? GymId { get; set; } = gymId;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastHeartbeatAt { get; set; } = DateTimeOffset.UtcNow;
    public string? ActiveExerciseId { get; set; }
    public int CompletedRepsInSet { get; set; }
    public HashSet<Guid> SessionSkippedEquipmentIds { get; } = [];
    public Dictionary<byte, CameraSensorState> Cameras { get; } = [];
}

public sealed record CameraSensorState(
    byte CameraSlot,
    string DeviceId,
    CameraAngle AngleHint,
    uint LastFrameSeq,
    float LastTargetScore,
    DateTimeOffset LastSeenAt);
