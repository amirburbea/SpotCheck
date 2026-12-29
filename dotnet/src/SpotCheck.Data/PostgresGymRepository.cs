using Npgsql;
using SpotCheck.Core;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Data;

public sealed class PostgresGymRepository(NpgsqlDataSource dataSource) : IGymRepository
{
    public async Task<IReadOnlyList<GymRecord>> ListVisibleGymsAsync(Guid accountId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            SELECT gym_id, created_by_account_id, name, visibility, wifi_ssid, latitude, longitude, geofence_radius_m, notes
            FROM gym
            WHERE archived_at IS NULL
              AND (visibility = 'hub' OR created_by_account_id = $1)
            ORDER BY name;
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        List<GymRecord> gyms = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            gyms.Add(ReadGym(reader));
        }
        return gyms;
    }

    public async Task<GymRecord> CreateGymAsync(
        Guid createdByAccountId,
        string name,
        string visibility,
        string? wifiSsid,
        double? latitude,
        double? longitude,
        int geofenceRadiusMeters,
        string? notes,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            INSERT INTO gym (created_by_account_id, name, visibility, wifi_ssid, latitude, longitude, geofence_radius_m, notes)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            RETURNING gym_id, created_by_account_id, name, visibility, wifi_ssid, latitude, longitude, geofence_radius_m, notes;
            """, conn);
        cmd.Parameters.AddWithValue(createdByAccountId);
        cmd.Parameters.AddWithValue(name);
        cmd.Parameters.AddWithValue(visibility);
        cmd.Parameters.AddWithValue((object?)wifiSsid ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)latitude ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)longitude ?? DBNull.Value);
        cmd.Parameters.AddWithValue(geofenceRadiusMeters);
        cmd.Parameters.AddWithValue((object?)notes ?? DBNull.Value);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ReadGym(reader);
    }

    public async Task<bool> PinGymLocationAsync(
        Guid gymId,
        Guid callerAccountId,
        double latitude,
        double longitude,
        int? geofenceRadiusMeters,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE gym
            SET latitude = $3,
                longitude = $4,
                geofence_radius_m = COALESCE($5, geofence_radius_m)
            WHERE gym_id = $1
              AND archived_at IS NULL
              AND (visibility = 'hub' OR created_by_account_id = $2);
            """, conn);
        cmd.Parameters.AddWithValue(gymId);
        cmd.Parameters.AddWithValue(callerAccountId);
        cmd.Parameters.AddWithValue(latitude);
        cmd.Parameters.AddWithValue(longitude);
        cmd.Parameters.AddWithValue((object?)geofenceRadiusMeters ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> ArchiveGymAsync(Guid gymId, Guid callerAccountId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE gym
            SET archived_at = now()
            WHERE gym_id = $1
              AND archived_at IS NULL
              AND (
                created_by_account_id = $2
                -- The creator was deleted, so any owner can look after the gym.
                OR (created_by_account_id IS NULL AND EXISTS (SELECT 1 FROM account WHERE account_id = $2 AND role = 'owner'))
              );
            """, conn);
        cmd.Parameters.AddWithValue(gymId);
        cmd.Parameters.AddWithValue(callerAccountId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<GymRecord?> FindBestMatchAsync(
        Guid accountId,
        string? wifiSsid,
        double? latitude,
        double? longitude,
        CancellationToken ct = default)
    {
        IReadOnlyList<GymRecord> gyms = await this.ListVisibleGymsAsync(accountId, ct).ConfigureAwait(false);
        // Priority 1: WiFi SSID match (works in basement/concrete gyms)
        if (!string.IsNullOrWhiteSpace(wifiSsid))
        {
            GymRecord? ssidMatch = gyms.FirstOrDefault(g =>
                string.Equals(g.WifiSsid, wifiSsid, StringComparison.OrdinalIgnoreCase));
            if (ssidMatch is not null)
            {
                return ssidMatch;
            }
        }
        // Priority 2: Closest gym within geofence_radius_m via Haversine
        if (latitude is not null && longitude is not null)
        {
            GymRecord? best = null;
            double bestDist = double.MaxValue;
            foreach (GymRecord gym in gyms)
            {
                if (gym.Latitude is null || gym.Longitude is null)
                {
                    continue;
                }
                double dist = GeoMath.DistanceMeters(latitude.Value, longitude.Value, gym.Latitude.Value, gym.Longitude.Value);
                if (dist <= gym.GeofenceRadiusMeters && dist < bestDist)
                {
                    bestDist = dist;
                    best = gym;
                }
            }
            return best;
        }
        return null;
    }

    public async Task<IReadOnlyList<GymEquipmentRecord>> ListEquipmentAsync(
        Guid gymId,
        Guid callerAccountId,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            SELECT ge.equipment_id, ge.gym_id, ge.equipment_type, ge.label, ge.quantity, ge.status, ge.notes, ge.updated_by_account_id
            FROM gym_equipment ge
            JOIN gym g ON g.gym_id = ge.gym_id
            WHERE ge.gym_id = $1
              AND g.archived_at IS NULL
              AND (g.visibility = 'hub' OR g.created_by_account_id = $2)
            ORDER BY ge.equipment_type, ge.label;
            """, conn);
        cmd.Parameters.AddWithValue(gymId);
        cmd.Parameters.AddWithValue(callerAccountId);
        List<GymEquipmentRecord> items = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(ReadEquipment(reader));
        }
        return items;
    }

    public async Task<GymEquipmentRecord?> AddEquipmentAsync(
        Guid gymId,
        string equipmentType,
        string label,
        int quantity,
        Guid updatedByAccountId,
        string? notes,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        // Verify caller can write to this gym (shared hub or private owner)
        await using (NpgsqlCommand authCheck = new("""
            SELECT 1 FROM gym
            WHERE gym_id = $1
              AND archived_at IS NULL
              AND (visibility = 'hub' OR created_by_account_id = $2);
            """, conn))
        {
            authCheck.Parameters.AddWithValue(gymId);
            authCheck.Parameters.AddWithValue(updatedByAccountId);
            if (await authCheck.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                return null;
            }
        }
        // Ensure canonical equipment_type exists so custom machines can be added smoothly.
        await using (NpgsqlCommand ensureType = new("""
            INSERT INTO equipment_type (equipment_type, display_name, category)
            VALUES ($1, $1, 'general')
            ON CONFLICT (equipment_type) DO NOTHING;
            """, conn))
        {
            ensureType.Parameters.AddWithValue(equipmentType);
            await ensureType.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using NpgsqlCommand cmd = new("""
            INSERT INTO gym_equipment (gym_id, equipment_type, label, quantity, updated_by_account_id, notes)
            VALUES ($1, $2, $3, $4, $5, $6)
            RETURNING equipment_id, gym_id, equipment_type, label, quantity, status, notes, updated_by_account_id;
            """, conn);
        cmd.Parameters.AddWithValue(gymId);
        cmd.Parameters.AddWithValue(equipmentType);
        cmd.Parameters.AddWithValue(label);
        cmd.Parameters.AddWithValue(quantity);
        cmd.Parameters.AddWithValue(updatedByAccountId);
        cmd.Parameters.AddWithValue((object?)notes ?? DBNull.Value);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ReadEquipment(reader);
    }

    public async Task<GymEquipmentRecord?> UpdateEquipmentAsync(
        Guid equipmentId,
        string equipmentType,
        string label,
        int quantity,
        Guid updatedByAccountId,
        string? notes,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (NpgsqlCommand ensureType = new("""
            INSERT INTO equipment_type (equipment_type, display_name, category)
            VALUES ($1, $1, 'general')
            ON CONFLICT (equipment_type) DO NOTHING;
            """, conn))
        {
            ensureType.Parameters.AddWithValue(equipmentType);
            await ensureType.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using NpgsqlCommand cmd = new("""
            UPDATE gym_equipment ge
            SET equipment_type = $2,
                label = $3,
                quantity = $4,
                updated_by_account_id = $5,
                notes = $6,
                updated_at = now()
            FROM gym g
            WHERE ge.equipment_id = $1
              AND g.gym_id = ge.gym_id
              AND g.archived_at IS NULL
              AND (g.visibility = 'hub' OR g.created_by_account_id = $5)
            RETURNING ge.equipment_id, ge.gym_id, ge.equipment_type, ge.label, ge.quantity, ge.status, ge.notes, ge.updated_by_account_id;
            """, conn);
        cmd.Parameters.AddWithValue(equipmentId);
        cmd.Parameters.AddWithValue(equipmentType);
        cmd.Parameters.AddWithValue(label);
        cmd.Parameters.AddWithValue(quantity);
        cmd.Parameters.AddWithValue(updatedByAccountId);
        cmd.Parameters.AddWithValue((object?)notes ?? DBNull.Value);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        return ReadEquipment(reader);
    }

    public async Task<bool> UpdateEquipmentStatusAsync(
        Guid equipmentId,
        string status,
        Guid updatedByAccountId,
        string? notes,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE gym_equipment ge
            SET status = $2,
                updated_by_account_id = $3,
                notes = COALESCE($4, ge.notes),
                updated_at = now()
            FROM gym g
            WHERE ge.equipment_id = $1
              AND g.gym_id = ge.gym_id
              AND g.archived_at IS NULL
              AND (g.visibility = 'hub' OR g.created_by_account_id = $3);
            """, conn);
        cmd.Parameters.AddWithValue(equipmentId);
        cmd.Parameters.AddWithValue(status);
        cmd.Parameters.AddWithValue(updatedByAccountId);
        cmd.Parameters.AddWithValue((object?)notes ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteEquipmentAsync(Guid equipmentId, Guid callerAccountId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            DELETE FROM gym_equipment ge
            USING gym g
            WHERE ge.equipment_id = $1
              AND g.gym_id = ge.gym_id
              AND g.archived_at IS NULL
              AND (g.visibility = 'hub' OR g.created_by_account_id = $2);
            """, conn);
        cmd.Parameters.AddWithValue(equipmentId);
        cmd.Parameters.AddWithValue(callerAccountId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    private static GymRecord ReadGym(NpgsqlDataReader r) => new(
        GymId: r.GetGuid(0),
        CreatedByAccountId: r.IsDBNull(1) ? null : r.GetGuid(1),
        Name: r.GetString(2),
        Visibility: r.GetString(3),
        WifiSsid: r.IsDBNull(4) ? null : r.GetString(4),
        Latitude: r.IsDBNull(5) ? null : r.GetDouble(5),
        Longitude: r.IsDBNull(6) ? null : r.GetDouble(6),
        GeofenceRadiusMeters: r.GetInt32(7),
        Notes: r.IsDBNull(8) ? null : r.GetString(8));

    private static GymEquipmentRecord ReadEquipment(NpgsqlDataReader r) => new(
        EquipmentId: r.GetGuid(0),
        GymId: r.GetGuid(1),
        EquipmentType: r.GetString(2),
        Label: r.GetString(3),
        Quantity: r.GetInt32(4),
        Status: r.GetString(5),
        Notes: r.IsDBNull(6) ? null : r.GetString(6),
        UpdatedByAccountId: r.IsDBNull(7) ? null : r.GetGuid(7));
}
