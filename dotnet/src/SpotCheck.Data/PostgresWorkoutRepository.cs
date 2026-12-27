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
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO workout_session (account_id, session_period, gym_id, status, last_heartbeat_at)
            VALUES ($1, tstzrange($2, NULL, '[)'), $3, 'active', $2);
            """, conn);

        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue((object?)gymId ?? DBNull.Value);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task TouchSessionHeartbeatAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset heartbeatAt, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE workout_session
            SET last_heartbeat_at = $3
            WHERE account_id = $1 AND lower(session_period) = $2 AND status = 'active';
            """, conn);

        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(startedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(heartbeatAt.ToUniversalTime());

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CompleteSessionAsync(Guid accountId, DateTimeOffset startedAt, DateTimeOffset endedAt, string summaryJson, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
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

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CommitCompletedSetAsync(CompletedSetPayload set, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct);

        await using (var setCmd = new NpgsqlCommand("""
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

            await setCmd.ExecuteNonQueryAsync(ct);
        }

        foreach (CompletedRepPayload rep in set.Reps)
        {
            await using var repCmd = new NpgsqlCommand("""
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

            await repCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<int> SweepAbandonedSessionsAsync(TimeSpan idleThreshold, CancellationToken ct = default)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - idleThreshold;

        await using var cmd = new NpgsqlCommand("""
            UPDATE workout_session
            SET session_period = tstzrange(
                  lower(session_period),
                  GREATEST(last_heartbeat_at, lower(session_period) + interval '1 second'),
                  '[)'),
                status = 'abandoned'
            WHERE status = 'active' AND last_heartbeat_at < $1;
            """, conn);

        cmd.Parameters.AddWithValue(cutoff.ToUniversalTime());
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
