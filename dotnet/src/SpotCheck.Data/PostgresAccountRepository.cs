using Npgsql;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Data;

public sealed class PostgresAccountRepository(NpgsqlDataSource dataSource) : IAccountRepository
{
    public async Task<AccountRecord> EnsureAccountAsync(
        Guid accountId,
        string oidcSubject,
        string? displayName,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using NpgsqlCommand cmd = new("""
            INSERT INTO account (account_id, oidc_subject, display_name)
            VALUES ($1, $2, $3)
            ON CONFLICT (oidc_subject) DO UPDATE
              SET display_name = COALESCE(EXCLUDED.display_name, account.display_name)
            RETURNING account_id, oidc_subject, display_name, preferences::text;
            """, conn);

        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(oidcSubject);
        cmd.Parameters.AddWithValue((object?)displayName ?? DBNull.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new AccountRecord(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3));
    }

    public async Task<AccountRecord?> UpdatePreferencesAsync(
        Guid accountId,
        string? displayNameOverride,
        string preferencesJson,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using NpgsqlCommand cmd = new("""
            UPDATE account
            SET display_name = COALESCE(NULLIF($2, ''), display_name),
                preferences = $3::jsonb
            WHERE account_id = $1
            RETURNING account_id, oidc_subject, display_name, preferences::text;
            """, conn);

        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue((object?)displayNameOverride?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue(preferencesJson);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return new AccountRecord(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3));
    }
}
