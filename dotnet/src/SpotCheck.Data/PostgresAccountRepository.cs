using System.Security.Cryptography;
using Npgsql;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Data;

public sealed class PostgresAccountRepository(NpgsqlDataSource dataSource) : IAccountRepository
{
    private const string InviteAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public async Task<AccountRecord> EnsureAccountAsync(
        Guid accountId,
        string oidcSubject,
        string? displayName,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            INSERT INTO account (account_id, oidc_subject, display_name)
            VALUES ($1, $2, $3)
            ON CONFLICT (oidc_subject) DO UPDATE
              SET display_name = COALESCE(EXCLUDED.display_name, account.display_name)
            RETURNING account_id, oidc_subject, display_name, preferences::text, role;
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(oidcSubject);
        cmd.Parameters.AddWithValue((object?)displayName ?? DBNull.Value);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ReadAccount(reader);
    }

    public async Task<AccountRecord?> FindByAccountIdAsync(Guid accountId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            SELECT account_id, oidc_subject, display_name, preferences::text, role
            FROM account
            WHERE account_id = $1;
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        return ReadAccount(reader);
    }

    public async Task<AccountRecord?> TryBootstrapOwnerAsync(
        Guid accountId,
        string oidcSubject,
        string? displayName,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            INSERT INTO account (account_id, oidc_subject, display_name, role)
            SELECT $1, $2, $3, 'owner'
            WHERE NOT EXISTS (SELECT 1 FROM account)
            RETURNING account_id, oidc_subject, display_name, preferences::text, role;
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(oidcSubject);
        cmd.Parameters.AddWithValue((object?)displayName ?? DBNull.Value);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        return ReadAccount(reader);
    }

    public async Task<AccountRecord?> UpdatePreferencesAsync(
        Guid accountId,
        string? displayNameOverride,
        string preferencesJson,
        CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE account
            SET display_name = COALESCE(NULLIF($2, ''), display_name),
                preferences = $3::jsonb
            WHERE account_id = $1
            RETURNING account_id, oidc_subject, display_name, preferences::text, role;
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue((object?)displayNameOverride?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue(preferencesJson);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        return ReadAccount(reader);
    }

    public async Task<IReadOnlyList<AccountRecord>> ListAccountsAsync(CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            SELECT account_id, oidc_subject, display_name, preferences::text, role
            FROM account
            ORDER BY CASE role WHEN 'owner' THEN 0 WHEN 'admin' THEN 1 ELSE 2 END, display_name NULLS LAST, oidc_subject;
            """, conn);
        List<AccountRecord> accounts = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            accounts.Add(ReadAccount(reader));
        }
        return accounts;
    }

    public async Task<AccountRecord?> UpdateRoleAsync(
        Guid targetAccountId,
        AccountRole newRole,
        CancellationToken ct = default)
    {
        if (newRole == AccountRole.Owner)
        {
            return null;
        }
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        // SQL-level owner protection: a rogue admin can never downgrade or overwrite an owner row.
        await using NpgsqlCommand cmd = new("""
            UPDATE account
            SET role = $2
            WHERE account_id = $1
              AND role <> 'owner'
            RETURNING account_id, oidc_subject, display_name, preferences::text, role;
            """, conn);
        cmd.Parameters.AddWithValue(targetAccountId);
        cmd.Parameters.AddWithValue(RoleToDbString(newRole));
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        return ReadAccount(reader);
    }

    public async Task<bool> DeleteAccountAsync(Guid targetAccountId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // SQL-level owner protection: a rogue admin can never delete an owner row.
        await using (NpgsqlCommand lockCmd = new("""
            SELECT 1 FROM account WHERE account_id = $1 AND role <> 'owner' FOR UPDATE;
            """, conn, tx))
        {
            lockCmd.Parameters.AddWithValue(targetAccountId);
            if (await lockCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                return false;
            }
        }
        // PERIOD foreign keys cannot cascade, so workouts go child-first. Locking the sessions first makes a set
        // being saved right now wait, instead of slipping in between the deletes. Shared gyms stay, without a creator.
        // Everything else cascades from the account row.
        foreach (string sql in new[]
        {
            "SELECT 1 FROM workout_session WHERE account_id = $1 FOR UPDATE;",
            "DELETE FROM exercise_rep WHERE account_id = $1;",
            "DELETE FROM exercise_set WHERE account_id = $1;",
            "DELETE FROM workout_session WHERE account_id = $1;",
            "DELETE FROM gym WHERE created_by_account_id = $1 AND visibility = 'private';",
            "DELETE FROM account WHERE account_id = $1 AND role <> 'owner';",
        })
        {
            await using NpgsqlCommand cmd = new(sql, conn, tx);
            cmd.Parameters.AddWithValue(targetAccountId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<HubInviteRecord> CreateInviteAsync(
        Guid createdByAccountId,
        TimeSpan ttl,
        CancellationToken ct = default)
    {
        string code = GenerateInviteCode();
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.Add(ttl);
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            INSERT INTO hub_invite (code, created_by_account_id, expires_at)
            VALUES ($1, $2, $3)
            RETURNING code, created_by_account_id, expires_at, redeemed_by_account_id, redeemed_at, created_at;
            """, conn);
        cmd.Parameters.AddWithValue(code);
        cmd.Parameters.AddWithValue(createdByAccountId);
        cmd.Parameters.AddWithValue(expiresAt);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ReadInvite(reader);
    }

    public async Task<IReadOnlyList<HubInviteRecord>> ListInvitesAsync(CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            SELECT code, created_by_account_id, expires_at, redeemed_by_account_id, redeemed_at, created_at
            FROM hub_invite
            ORDER BY created_at DESC
            LIMIT 50;
            """, conn);
        List<HubInviteRecord> invites = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            invites.Add(ReadInvite(reader));
        }
        return invites;
    }

    public async Task<AccountRecord?> RedeemInviteAsync(
        string code,
        Guid accountId,
        string oidcSubject,
        string? displayName,
        CancellationToken ct = default)
    {
        string normalized = NormalizeInviteCode(code);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // The invite row references the account, so the account comes first; an unusable code rolls it back.
        AccountRecord created;
        await using (NpgsqlCommand insertCmd = new("""
            INSERT INTO account (account_id, oidc_subject, display_name, role)
            VALUES ($1, $2, $3, 'user')
            ON CONFLICT (oidc_subject) DO UPDATE
              SET display_name = COALESCE(EXCLUDED.display_name, account.display_name)
            RETURNING account_id, oidc_subject, display_name, preferences::text, role;
            """, conn, tx))
        {
            insertCmd.Parameters.AddWithValue(accountId);
            insertCmd.Parameters.AddWithValue(oidcSubject);
            insertCmd.Parameters.AddWithValue((object?)displayName ?? DBNull.Value);
            await using NpgsqlDataReader reader = await insertCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            created = ReadAccount(reader);
        }
        await using (NpgsqlCommand claimCmd = new("""
            UPDATE hub_invite
            SET redeemed_by_account_id = $2,
                redeemed_at = now()
            WHERE code = $1
              AND redeemed_at IS NULL
              AND expires_at > now();
            """, conn, tx))
        {
            claimCmd.Parameters.AddWithValue(normalized);
            claimCmd.Parameters.AddWithValue(accountId);
            int claimed = await claimCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (claimed == 0)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return null;
            }
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return created;
    }

    private static string GenerateInviteCode()
    {
        char[] chars = new char[9];
        for (int i = 0; i < 9; i++)
        {
            if (i == 4)
            {
                chars[i] = '-';
            }
            else
            {
                chars[i] = InviteAlphabet[RandomNumberGenerator.GetInt32(InviteAlphabet.Length)];
            }
        }
        return new string(chars);
    }

    private static string NormalizeInviteCode(string raw)
    {
        string clean = raw.Trim().ToUpperInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (clean.Length == 8 && !clean.Contains('-', StringComparison.Ordinal))
        {
            return $"{clean[..4]}-{clean[4..]}";
        }
        return clean;
    }

    private static string RoleToDbString(AccountRole role) => role switch
    {
        AccountRole.Owner => "owner",
        AccountRole.Admin => "admin",
        _ => "user",
    };

    private static AccountRole ParseRole(string raw) => raw.ToLowerInvariant() switch
    {
        "owner" => AccountRole.Owner,
        "admin" => AccountRole.Admin,
        _ => AccountRole.User,
    };

    private static AccountRecord ReadAccount(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetString(3),
        ParseRole(reader.GetString(4)));

    private static HubInviteRecord ReadInvite(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetGuid(1),
        reader.GetFieldValue<DateTimeOffset>(2),
        reader.IsDBNull(3) ? null : reader.GetGuid(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.GetFieldValue<DateTimeOffset>(5));
}
