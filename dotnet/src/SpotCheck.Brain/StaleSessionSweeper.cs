using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

/// <summary>
/// Periodically closes orphaned 'active' workout_session rows at their last_heartbeat_at
/// so crashes or WiFi drops never block future sessions under PostgreSQL 18 WITHOUT OVERLAPS.
/// </summary>
public sealed class StaleSessionSweeper(
    IWorkoutRepository workouts,
    ILogger<StaleSessionSweeper> logger) : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan IdleThreshold = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Sweep once on startup for any sessions left open across a server restart.
        await this.RunSweepSafeAsync(stoppingToken).ConfigureAwait(false);
        using PeriodicTimer timer = new(SweepInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await this.RunSweepSafeAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunSweepSafeAsync(CancellationToken ct)
    {
        try
        {
            int closed = await workouts.SweepAbandonedSessionsAsync(IdleThreshold, ct).ConfigureAwait(false);
            if (closed > 0)
            {
                logger.LogInformation("Closed {Count} abandoned workout session(s).", closed);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Stale session sweep failed (database may still be starting).");
        }
    }
}
