using Npgsql;
using NpgsqlTypes;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Data;

/// <summary>
/// PostgreSQL 18 temporal repository using native tstzrange WITHOUT OVERLAPS + PERIOD foreign keys.
/// </summary>
public sealed class PostgresWorkoutRepository(NpgsqlDataSource dataSource) : IWorkoutRepository
{
    public async Task OpenSessionAsync(Guid accountId, DateTimeOffset startedAt, Guid? gymId, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // A retry after a lost reply may find the session already open.
        await using (NpgsqlCommand existsCmd = new("""
            SELECT EXISTS (SELECT 1 FROM workout_session WHERE account_id = $1 AND lower(session_period) = $2);
            """, conn, tx))
        {
            existsCmd.Parameters.AddWithValue(accountId);
            existsCmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
            if (await existsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
            {
                return;
            }
        }
        // A Brain restart can leave this account's previous session open-ended, which would overlap the new one
        // and block every save. Close it at its last activity, never earlier than a set it already contains.
        await using (NpgsqlCommand closeCmd = new("""
            UPDATE workout_session s
            SET session_period = tstzrange(
                  lower(s.session_period),
                  GREATEST(
                    LEAST(GREATEST(s.last_heartbeat_at, lower(s.session_period) + interval '1 second'), $2),
                    (SELECT max(upper(e.set_period))
                     FROM exercise_set e
                     WHERE e.account_id = s.account_id AND e.set_period && s.session_period)),
                  '[)'),
                status = 'abandoned'
            WHERE s.account_id = $1 AND s.status = 'active' AND lower(s.session_period) < $2;
            """, conn, tx))
        {
            closeCmd.Parameters.AddWithValue(accountId);
            closeCmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
            await closeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using NpgsqlCommand cmd = new("""
            INSERT INTO workout_session (account_id, session_period, gym_id, status, last_heartbeat_at)
            VALUES ($1, tstzrange($2, NULL, '[)'), $3, 'active', GREATEST($2, now()));
            """, conn, tx);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue((object?)gymId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> TouchSessionHeartbeatAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset heartbeatAt, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE workout_session
            SET last_heartbeat_at = $3
            WHERE account_id = $1 AND lower(session_period) = $2 AND status = 'active';
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(heartbeatAt.ToUniversalTime());
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task CompleteSessionAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset endedAt, string summaryJson, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("""
            UPDATE workout_session
            SET session_period = tstzrange(lower(session_period), $3, '[)'),
                status = 'completed',
                last_heartbeat_at = $3,
                summary = $4::jsonb
            WHERE account_id = $1 AND lower(session_period) = $2 AND status = 'active';
            """, conn);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(endedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(summaryJson);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task CommitCompletedSetAsync(CompletedSetPayload set, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // A retry after a lost reply may find the set already stored, always together with its reps.
        await using (NpgsqlCommand existsCmd = new("""
            SELECT EXISTS (SELECT 1 FROM exercise_set WHERE account_id = $1 AND set_period = tstzrange($2, $3, '[)'));
            """, conn, tx))
        {
            existsCmd.Parameters.AddWithValue(set.AccountId);
            existsCmd.Parameters.AddWithValue(set.SetStart.ToUniversalTime());
            existsCmd.Parameters.AddWithValue(set.SetEnd.ToUniversalTime());
            if (await existsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
            {
                return;
            }
        }
        // After a long database outage the sweeper may have closed this session before its sets arrived, so reopen it.
        // The heartbeat moves with the set, so a later sweep can never cut the session short of it.
        await using (NpgsqlCommand sessionCmd = new("""
            UPDATE workout_session
            SET session_period = tstzrange(lower(session_period), NULL, '[)'),
                status = 'active',
                last_heartbeat_at = GREATEST(last_heartbeat_at, $3)
            WHERE account_id = $1 AND lower(session_period) = $2 AND status IN ('active', 'abandoned');
            """, conn, tx))
        {
            sessionCmd.Parameters.AddWithValue(set.AccountId);
            sessionCmd.Parameters.AddWithValue(set.SessionStart.ToUniversalTime());
            sessionCmd.Parameters.AddWithValue(set.SetEnd.ToUniversalTime());
            await sessionCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (NpgsqlCommand setCmd = new("""
            INSERT INTO exercise_set (
              account_id, set_period, exercise_id, weight_kg, target_reps, rpe, camera_count, metrics_summary
            )
            VALUES ($1, tstzrange($2, $3, '[)'), $4, $5, $6, $7, $8, $9::jsonb);
            """, conn, tx))
        {
            setCmd.Parameters.AddWithValue(set.AccountId);
            setCmd.Parameters.AddWithValue(set.SetStart.ToUniversalTime());
            setCmd.Parameters.AddWithValue(set.SetEnd.ToUniversalTime());
            setCmd.Parameters.AddWithValue(set.ExerciseId);
            setCmd.Parameters.AddWithValue((object?)set.WeightKg ?? DBNull.Value);
            setCmd.Parameters.AddWithValue((object?)set.TargetReps ?? DBNull.Value);
            setCmd.Parameters.AddWithValue((object?)set.Rpe ?? DBNull.Value);
            setCmd.Parameters.AddWithValue(set.CameraCount);
            setCmd.Parameters.AddWithValue(set.MetricsSummaryJson);
            await setCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        foreach (CompletedRepPayload rep in set.Reps)
        {
            await using NpgsqlCommand repCmd = new("""
                INSERT INTO exercise_rep (
                  account_id, rep_period, rep_number, eccentric_ms, concentric_ms,
                  min_angle, max_angle, avg_confidence, form_flags
                )
                VALUES ($1, tstzrange($2, $3, '[)'), $4, $5, $6, $7, $8, $9, $10::jsonb);
                """, conn, tx);
            repCmd.Parameters.AddWithValue(set.AccountId);
            repCmd.Parameters.AddWithValue(rep.RepStart.ToUniversalTime());
            repCmd.Parameters.AddWithValue(rep.RepEnd.ToUniversalTime());
            repCmd.Parameters.AddWithValue(rep.RepNumber);
            repCmd.Parameters.AddWithValue((object?)rep.EccentricMs ?? DBNull.Value);
            repCmd.Parameters.AddWithValue((object?)rep.ConcentricMs ?? DBNull.Value);
            repCmd.Parameters.AddWithValue((object?)rep.MinAngle ?? DBNull.Value);
            repCmd.Parameters.AddWithValue((object?)rep.MaxAngle ?? DBNull.Value);
            repCmd.Parameters.AddWithValue((object?)rep.AvgConfidence ?? DBNull.Value);
            repCmd.Parameters.AddWithValue(rep.FormFlagsJson);
            await repCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SweepAbandonedSessionsAsync(TimeSpan idleThreshold, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - idleThreshold;
        await using NpgsqlCommand cmd = new("""
            UPDATE workout_session
            SET session_period = tstzrange(
                  lower(session_period),
                  GREATEST(last_heartbeat_at, lower(session_period) + interval '1 second'),
                  '[)'),
                status = 'abandoned'
            WHERE status = 'active' AND last_heartbeat_at < $1;
            """, conn);
        cmd.Parameters.AddWithValue(cutoff.ToUniversalTime());
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
