namespace Hell.Backend.Services;

public class FileWatcherService : IDisposable
{
    private readonly BlockVerificationService _blockVerificationService;
    private readonly int _debounceMs;
    private readonly NotificationHub _hub;
    private readonly IgnoreRuleService _ignoreRuleService;
    private readonly object _lock = new();
    private readonly ILogger<FileWatcherService> _logger;
    private int _activeConsumers;
    private Timer? _debounceTimer;
    private List<IgnoreRule> _rules = [];
    private FileSystemWatcher? _watcher;
    private string _workspacePath = "";

    public FileWatcherService(IConfiguration configuration, IgnoreRuleService ignoreRuleService,
        NotificationHub hub, BlockVerificationService blockVerificationService,
        ILogger<FileWatcherService> logger)
    {
        _hub = hub;
        _ignoreRuleService = ignoreRuleService;
        _blockVerificationService = blockVerificationService;
        _logger = logger;
        _debounceMs = configuration.GetValue("FileWatching:DebounceMs", 200);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _activeConsumers = 0;
        }

        StopWatcherInternal();
    }

    public void IncrementConsumers()
    {
        lock (_lock)
        {
            _activeConsumers++;
        }
    }

    public void DecrementConsumers()
    {
        bool shouldStop = false;
        lock (_lock)
        {
            _activeConsumers--;
            if (_activeConsumers <= 0)
            {
                _activeConsumers = 0;
                shouldStop = true;
            }
        }

        if (shouldStop)
            StopWatcherInternal();
    }

    public void StartWatching(string workspacePath)
    {
        IncrementConsumers();

        try
        {
            StopWatcherInternal();
            _workspacePath = Path.GetFullPath(workspacePath);

            if (!Directory.Exists(_workspacePath))
            {
                _logger.LogWarning("StartWatching: directory does not exist: {Path}", _workspacePath);
                return;
            }

            _rules = _ignoreRuleService.LoadIgnoreRules(_workspacePath, [], true, _workspacePath);

                        _watcher = new FileSystemWatcher(_workspacePath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName
                    | NotifyFilters.DirectoryName
                    | NotifyFilters.LastWrite
                    | NotifyFilters.Size
            };

            _watcher.Created += OnFileSystemEvent;
            _watcher.Changed += OnFileSystemEvent;
            _watcher.Deleted += OnFileSystemEvent;
            _watcher.Renamed += OnRenamedEvent;
            _watcher.Error += OnWatcherError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start watching {Path}", workspacePath);
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogError(e.GetException(), "FileSystemWatcher error for {Path}", _workspacePath);
    }

    public void StopWatching()
    {
        DecrementConsumers();
    }

    private void StopWatcherInternal()
    {
        lock (_lock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnFileSystemEvent;
            _watcher.Changed -= OnFileSystemEvent;
            _watcher.Deleted -= OnFileSystemEvent;
            _watcher.Renamed -= OnRenamedEvent;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        if (IsIgnored(e.FullPath)) return;
        ScheduleNotify();
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (IsIgnored(e.FullPath) && IsIgnored(e.OldFullPath)) return;
        ScheduleNotify();
    }

    private bool IsIgnored(string fullPath)
    {
        string rel = Path.GetRelativePath(_workspacePath, fullPath).Replace('\\', '/');
        return _ignoreRuleService.IsIgnored(rel, Directory.Exists(fullPath), _rules);
    }

    private void ScheduleNotify()
    {
        lock (_lock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(async _ =>
            {
                try
                {
                    await _hub.BroadcastAsync("file_changed", null);
                    await _blockVerificationService.VerifyBlocksForWorkspaceAsync(_workspacePath);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during file-change verification for {Path}", _workspacePath);
                }
            }, null, _debounceMs, Timeout.Infinite);
        }
    }
}