using SpotCheck.Core;

namespace SpotCheck.Brain;

/// <summary>
/// Watches the exercises/*.json directory and atomically reloads <see cref="ExerciseCatalog"/>
/// after a short debounce window so edits and new lifts take effect without restarting the Brain.
/// </summary>
public sealed class ExerciseCatalogWatcher(
    string directoryPath,
    ExerciseCatalog catalog,
    ILogger<ExerciseCatalogWatcher> logger,
    TimeSpan? debounceDelay = null) : IHostedService, IDisposable
{
    private readonly TimeSpan _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(400);
    private readonly Lock _timerGate = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directoryPath))
        {
            logger.LogWarning("Exercises directory '{Dir}' does not exist; hot reload disabled.", directoryPath);
            return;
        }

        this._debounceTimer = new Timer(_ => this.PerformReload(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        this._watcher = new FileSystemWatcher(directoryPath, "*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
            EnableRaisingEvents = true,
        };

        this._watcher.Changed += this.OnFileEvent;
        this._watcher.Created += this.OnFileEvent;
        this._watcher.Deleted += this.OnFileEvent;
        this._watcher.Renamed += this.OnRenamedEvent;
        this._watcher.Error += (_, e) => logger.LogWarning(e.GetException(), "FileSystemWatcher error on '{Dir}'.", directoryPath);

        logger.LogInformation("Watching '{Dir}' for exercise JSON changes (debounce {Ms} ms).", directoryPath, this._debounceDelay.TotalMilliseconds);
    }

    public async Task StopAsync(CancellationToken cancellationToken) =>
        this.Dispose();

    private void OnFileEvent(object sender, FileSystemEventArgs e) => this.ScheduleReload();

    private void OnRenamedEvent(object sender, RenamedEventArgs e) => this.ScheduleReload();

    private void ScheduleReload()
    {
        lock (this._timerGate)
        {
            this._debounceTimer?.Change(this._debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void PerformReload()
    {
        ExerciseReloadResult result = catalog.ReloadFromDirectory(directoryPath);
        if (result.Errors.Count > 0)
        {
            logger.LogWarning(
                "Reloaded {Count} exercises from '{Dir}' with {ErrCount} error(s): {Errors}",
                result.LoadedCount, directoryPath, result.Errors.Count, string.Join("; ", result.Errors));
        }
        else
        {
            logger.LogInformation("Hot-reloaded {Count} exercise definition(s) from '{Dir}'.", result.LoadedCount, directoryPath);
        }
    }

    public void Dispose()
    {
        lock (this._timerGate)
        {
            this._debounceTimer?.Dispose();
            this._debounceTimer = null;
        }

        if (this._watcher is not null)
        {
            this._watcher.EnableRaisingEvents = false;
            this._watcher.Dispose();
            this._watcher = null;
        }
    }
}
