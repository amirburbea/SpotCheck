using System.Data.Common;
using System.Net.Sockets;
using System.Text.Json;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

/// <summary>Sets not stored yet, and sets of the current workout the database refused for good.</summary>
public readonly record struct SaveQueueStatus(int PendingSets, int FailedSets);

/// <summary>
/// Writes one account's workout to the database in order, retrying until the database accepts it.
/// It belongs to the account rather than the socket, so a dropped connection never cancels a save.
/// Unsaved work is held in memory only and does not survive a Brain restart.
/// </summary>
public sealed class WorkoutSaveQueue(ILogger? logger = null)
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Queue<PendingSave> _pending = new();
    private bool _running;
    private int _pendingSets;
    private int _failedSets;

    public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Raised on a background thread; read <see cref="Status"/> for the latest values.</summary>
    public event Action? StatusChanged;

    public SaveQueueStatus Status
    {
        get
        {
            lock (this._gate)
            {
                return new SaveQueueStatus(this._pendingSets, this._failedSets);
            }
        }
    }

    public void ResetFailures()
    {
        lock (this._gate)
        {
            this._failedSets = 0;
        }
    }

    /// <summary>
    /// Adds a write behind everything already waiting. The task completes with true once it is stored,
    /// or false if the database refused it for a reason that retrying cannot fix.
    /// </summary>
    public Task<bool> EnqueueAsync(string description, Func<CancellationToken, Task> save, CompletedSetPayload? set = null)
    {
        PendingSave item = new(description, save, set, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (this._gate)
        {
            this._pending.Enqueue(item);
            if (set is not null)
            {
                this._pendingSets++;
            }
            if (!this._running)
            {
                this._running = true;
                _ = Task.Run(this.DrainAsync);
            }
        }
        if (set is not null)
        {
            this.StatusChanged?.Invoke();
        }
        return item.Settled.Task;
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            PendingSave item;
            lock (this._gate)
            {
                if (!this._pending.TryPeek(out item!))
                {
                    this._running = false;
                    return;
                }
            }
            bool saved = await this.SaveWithRetryAsync(item).ConfigureAwait(false);
            lock (this._gate)
            {
                this._pending.Dequeue();
                if (item.Set is not null)
                {
                    this._pendingSets--;
                    this._failedSets += saved ? 0 : 1;
                }
            }
            item.Settled.SetResult(saved);
            if (item.Set is not null)
            {
                this.StatusChanged?.Invoke();
            }
        }
    }

    private async Task<bool> SaveWithRetryAsync(PendingSave item)
    {
        TimeSpan delay = this.FirstRetryDelay;
        while (true)
        {
            try
            {
                using CancellationTokenSource timeout = new(AttemptTimeout);
                await item.Save(timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (CanRetry(ex))
            {
                logger?.LogWarning(ex, "Could not {Description}; retrying in {Delay}.", item.Description, delay);
            }
            catch (Exception ex)
            {
                // The payload goes to the log so a refused set can still be recovered by hand.
                logger?.LogError(ex, "Database refused to {Description}; giving up. Payload: {Payload}",
                    item.Description, item.Set is null ? null : JsonSerializer.Serialize(item.Set));
                return false;
            }
            await Task.Delay(delay).ConfigureAwait(false);
            delay = delay * 2 < MaxRetryDelay ? delay * 2 : MaxRetryDelay;
        }
    }

    /// <summary>SQLSTATE classes 22 (bad data) and 23 (constraint violation) fail the same way every time.</summary>
    private static bool CanRetry(Exception ex) => ex switch
    {
        DbException { SqlState: { } state } => !state.StartsWith("22", StringComparison.Ordinal) && !state.StartsWith("23", StringComparison.Ordinal),
        DbException or TimeoutException or IOException or SocketException or OperationCanceledException => true,
        _ => false,
    };

    private sealed record PendingSave(
        string Description,
        Func<CancellationToken, Task> Save,
        CompletedSetPayload? Set,
        TaskCompletionSource<bool> Settled);
}
