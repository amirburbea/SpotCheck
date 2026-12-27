using SpotCheck.Core;

namespace SpotCheck.Brain;

/// <summary>
/// Watches the exercises/*.json directory and atomically reloads <see cref="ExerciseCatalog"/>
/// after a short debounce window so edits and new lifts take effect without restarting the Brain.
/// </summary>
public sealed class ExerciseCatalogWatcher : IHostedService, IDisposable
{
    private readonly string _directoryPath;
    private readonly ExerciseCatalog _catalog;
    private readonly ILogger<ExerciseCatalogWatcher> _logger;
    private readonly TimeSpan _debounceDelay;
    private readonly Lock _timerGate = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;

    public ExerciseCatalogWatcher(
        string directoryPath,
        ExerciseCatalog catalog,
        ILogger<ExerciseCatalogWatcher> logger,
        TimeSpan? debounceDelay = null)
    {
        _directoryPath = directoryPath;
        _catalog = catalog;
        _logger = logger;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(400);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_directoryPath))
        {
            _logger.LogWarning("Exercises directory '{Dir}' does not exist; hot reload disabled.", _directoryPath);
            return Task.CompletedTask;
        }

        _debounceTimer = new Timer(_ => PerformReload(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        _watcher = new FileSystemWatcher(_directoryPath, "*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
            EnableRaisingEvents = true,
        };

        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Deleted += OnFileEvent;
        _watcher.Renamed += OnRenamedEvent;
        _watcher.Error += (_, e) => _logger.LogWarning(e.GetException(), "FileSystemWatcher error on '{Dir}'.", _directoryPath);

        _logger.LogInformation("Watching '{Dir}' for exercise JSON changes (debounce {Ms} ms).", _directoryPath, _debounceDelay.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) => ScheduleReload();

    private void OnRenamedEvent(object sender, RenamedEventArgs e) => ScheduleReload();

    private void ScheduleReload()
    {
        lock (_timerGate)
        {
            _debounceTimer?.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void PerformReload()
    {
        ExerciseReloadResult result = _catalog.ReloadFromDirectory(_directoryPath);
        if (result.Errors.Count > 0)
        {
            _logger.LogWarning(
                "Reloaded {Count} exercises from '{Dir}' with {ErrCount} error(s): {Errors}",
                result.LoadedCount, _directoryPath, result.Errors.Count, string.Join("; ", result.Errors));
        }
        else
        {
            _logger.LogInformation("Hot-reloaded {Count} exercise definition(s) from '{Dir}'.", result.LoadedCount, _directoryPath);
        }
    }

    public void Dispose()
    {
        lock (_timerGate)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }
}
