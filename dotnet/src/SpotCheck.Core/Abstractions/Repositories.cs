using System.Text.Json.Serialization;

namespace SpotCheck.Core.Abstractions;

[JsonConverter(typeof(JsonStringEnumConverter<AccountRole>))]
public enum AccountRole
{
    [JsonStringEnumMemberName("owner")]
    Owner,

    [JsonStringEnumMemberName("admin")]
    Admin,

    [JsonStringEnumMemberName("user")]
    User,
}

public sealed record AccountRecord(
    Guid AccountId,
    string OidcSubject,
    string? DisplayName,
    string PreferencesJson,
    AccountRole Role = AccountRole.User);

public sealed record HubInviteRecord(
    string Code,
    Guid CreatedByAccountId,
    DateTimeOffset ExpiresAt,
    Guid? RedeemedByAccountId,
    DateTimeOffset? RedeemedAt,
    DateTimeOffset CreatedAt);

public sealed record GymRecord(
    Guid GymId,
    Guid? CreatedByAccountId,
    string Name,
    string Visibility,
    string? WifiSsid,
    double? Latitude,
    double? Longitude,
    int GeofenceRadiusMeters,
    string? Notes);

public sealed record GymEquipmentRecord(
    Guid EquipmentId,
    Guid GymId,
    string EquipmentType,
    string Label,
    int Quantity,
    string Status,
    string? Notes,
    Guid? UpdatedByAccountId);

public sealed record CompletedSetPayload(
    Guid AccountId,
    DateTimeOffset SessionStart,
    DateTimeOffset SetStart,
    DateTimeOffset SetEnd,
    string ExerciseId,
    decimal? WeightKg,
    int? TargetReps,
    decimal? Rpe,
    int CameraCount,
    string MetricsSummaryJson,
    IReadOnlyList<CompletedRepPayload> Reps);

public sealed record CompletedRepPayload(
    DateTimeOffset RepStart,
    DateTimeOffset RepEnd,
    int RepNumber,
    int? EccentricMs,
    int? ConcentricMs,
    decimal? MinAngle,
    decimal? MaxAngle,
    decimal? AvgConfidence,
    string FormFlagsJson);

public interface IAccountRepository
{
    Task<AccountRecord> EnsureAccountAsync(Guid accountId, string oidcSubject, string? displayName, CancellationToken ct = default);
    Task<AccountRecord?> FindByAccountIdAsync(Guid accountId, CancellationToken ct = default);
    Task<AccountRecord?> TryBootstrapOwnerAsync(Guid accountId, string oidcSubject, string? displayName, CancellationToken ct = default);
    Task<AccountRecord?> UpdatePreferencesAsync(Guid accountId, string? displayNameOverride, string preferencesJson, CancellationToken ct = default);
    Task<IReadOnlyList<AccountRecord>> ListAccountsAsync(CancellationToken ct = default);
    Task<AccountRecord?> UpdateRoleAsync(Guid targetAccountId, AccountRole newRole, CancellationToken ct = default);
    /// <summary>
    /// Permanently deletes an account with its workouts, private gyms and invites. Returns false if it does not exist or is an owner.
    /// </summary>
    Task<bool> DeleteAccountAsync(Guid targetAccountId, CancellationToken ct = default);
    Task<HubInviteRecord> CreateInviteAsync(Guid createdByAccountId, TimeSpan ttl, CancellationToken ct = default);
    Task<IReadOnlyList<HubInviteRecord>> ListInvitesAsync(CancellationToken ct = default);
    Task<AccountRecord?> RedeemInviteAsync(string code, Guid accountId, string oidcSubject, string? displayName, CancellationToken ct = default);
}

public interface IGymRepository
{
    Task<IReadOnlyList<GymRecord>> ListVisibleGymsAsync(Guid accountId, CancellationToken ct = default);
    Task<GymRecord> CreateGymAsync(Guid createdByAccountId, string name, string visibility, string? wifiSsid, double? latitude, double? longitude, int geofenceRadiusMeters, string? notes, CancellationToken ct = default);
    Task<bool> PinGymLocationAsync(Guid gymId, Guid callerAccountId, double latitude, double longitude, int? geofenceRadiusMeters, CancellationToken ct = default);
    Task<bool> ArchiveGymAsync(Guid gymId, Guid callerAccountId, CancellationToken ct = default);
    Task<GymRecord?> FindBestMatchAsync(Guid accountId, string? wifiSsid, double? latitude, double? longitude, CancellationToken ct = default);
    Task<IReadOnlyList<GymEquipmentRecord>> ListEquipmentAsync(Guid gymId, Guid callerAccountId, CancellationToken ct = default);
    Task<GymEquipmentRecord?> AddEquipmentAsync(Guid gymId, string equipmentType, string label, int quantity, Guid updatedByAccountId, string? notes, CancellationToken ct = default);
    Task<GymEquipmentRecord?> UpdateEquipmentAsync(Guid equipmentId, string equipmentType, string label, int quantity, Guid updatedByAccountId, string? notes, CancellationToken ct = default);
    Task<bool> UpdateEquipmentStatusAsync(Guid equipmentId, string status, Guid updatedByAccountId, string? notes, CancellationToken ct = default);
    Task<bool> DeleteEquipmentAsync(Guid equipmentId, Guid callerAccountId, CancellationToken ct = default);
}

/// <summary>Opening, committing and completing are safe to repeat, because a save is retried when its reply is lost.</summary>
public interface IWorkoutRepository
{
    Task OpenSessionAsync(Guid accountId, DateTimeOffset startedAt, Guid? gymId, CancellationToken ct = default);
    /// <summary>Returns false when the session is no longer active, so no further sets can be saved to it.</summary>
    Task<bool> TouchSessionHeartbeatAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset heartbeatAt, CancellationToken ct = default);
    Task CompleteSessionAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset endedAt, string summaryJson, CancellationToken ct = default);
    Task CommitCompletedSetAsync(CompletedSetPayload set, CancellationToken ct = default);
    Task<int> SweepAbandonedSessionsAsync(TimeSpan idleThreshold, CancellationToken ct = default);
}
