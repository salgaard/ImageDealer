using System.IO;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Services;

/// <summary>
/// Wraps FileSystemWatcher to monitor a folder for file create/change events,
/// exposes a FilesArrived event, and handles watcher errors with restart logic.
/// </summary>
public interface IFolderWatcher : IDisposable
{
    /// <summary>
    /// Raised when a file is created or changed in the watched folder.
    /// </summary>
    event EventHandler? FilesArrived;

    /// <summary>
    /// Starts watching the configured folder.
    /// </summary>
    void Start();
}

/// <summary>
/// Watches a folder for file system events, raises FilesArrived when files appear,
/// and attempts to restart the watcher on errors.
/// </summary>
public sealed class FolderWatcherService : IFolderWatcher
{
    private readonly ILogger _logger;
    private readonly string _watchPath;
    private readonly NotifyFilters _notifyFilter;
    private readonly bool _subscribeToChanged;
    private FileSystemWatcher? _watcher;

    /// <summary>Creates the folder watcher with path, notify filter, and optional Changed subscription.</summary>
    public FolderWatcherService(
        ILogger logger,
        string watchPath,
        NotifyFilters notifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        bool subscribeToChanged = true)
    {
        _logger = logger;
        _watchPath = watchPath;
        _notifyFilter = notifyFilter;
        _subscribeToChanged = subscribeToChanged;
    }

    /// <summary>
    /// Raised when a file is created or changed in the watched folder.
    /// </summary>
    public event EventHandler? FilesArrived;

    /// <summary>
    /// Starts watching the configured folder.
    /// </summary>
    public void Start()
    {
        CreateAndStartWatcher();
    }

    /// <summary>Creates and starts a new FileSystemWatcher with the configured path and filters.</summary>
    private void CreateAndStartWatcher()
    {
        _watcher = new FileSystemWatcher(_watchPath)
        {
            EnableRaisingEvents = true,
            IncludeSubdirectories = true,
            NotifyFilter = _notifyFilter,
            InternalBufferSize = 64 * 1024
        };

        _watcher.Created += OnFileEvent;
        if (_subscribeToChanged)
            _watcher.Changed += OnFileEvent;

        _watcher.Error += OnWatcherError;
    }

    /// <summary>Handles FileSystemWatcher errors by recreating the watcher.</summary>
    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogError(e.GetException(), "FileSystemWatcher error — recreating watcher");
        try
        {
            _watcher?.Dispose();
            _watcher = null;
            CreateAndStartWatcher();
            _logger.LogInformation("FileSystemWatcher recreated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "FileSystemWatcher recreation failed — falling back to 5-minute polling");
        }

        FilesArrived?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Handles FileSystemWatcher events and raises FilesArrived to notify subscribers.</summary>
    private void OnFileEvent(object sender, FileSystemEventArgs e) => FilesArrived?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Disposes the underlying FileSystemWatcher.
    /// </summary>
    public void Dispose() => _watcher?.Dispose();
}
