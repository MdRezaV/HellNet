using Hell.Backend.Services;

namespace Hell.Backend.Services;

public class FileWatcherService : IDisposable
{
    private readonly IgnoreRuleService _ignoreRuleService;
    private readonly int _debounceMs;
    private FileSystemWatcher? _watcher;
    private List<IgnoreRule> _rules = new();
    private string _workspacePath = "";
    private Timer? _debounceTimer;
    private readonly object _lock = new();
    private readonly List<Action> _listeners = new();

    public FileWatcherService(IConfiguration configuration, IgnoreRuleService ignoreRuleService)
    {
        _ignoreRuleService = ignoreRuleService;
        _debounceMs = configuration.GetValue<int>("FileWatching:DebounceMs", 200);
    }

    public void RegisterListener(Action onChange)
    {
        lock (_lock) { _listeners.Add(onChange); }
    }

    public void UnregisterListener(Action onChange)
    {
        lock (_lock) { _listeners.Remove(onChange); }
    }

    public void StartWatching(string workspacePath)
    {
        StopWatching();

        _workspacePath = Path.GetFullPath(workspacePath);
        _rules = _ignoreRuleService.LoadIgnoreRules(_workspacePath, new List<IgnoreRule>(), true, _workspacePath);

        _watcher = new FileSystemWatcher(_workspacePath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName
                         | NotifyFilters.DirectoryName
                         | NotifyFilters.LastWrite
        };

        _watcher.Created += OnFileSystemEvent;
        _watcher.Changed += OnFileSystemEvent;
        _watcher.Deleted += OnFileSystemEvent;
        _watcher.Renamed += OnRenamedEvent;
        _watcher.EnableRaisingEvents = true;
    }

    public void StopWatching()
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
        var rel = Path.GetRelativePath(_workspacePath, fullPath).Replace('\\', '/');
        return _ignoreRuleService.IsIgnored(rel, Directory.Exists(fullPath), _rules);
    }

    private void ScheduleNotify()
    {
        lock (_lock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ => NotifyListeners(), null, _debounceMs, Timeout.Infinite);
        }
    }

    private void NotifyListeners()
    {
        List<Action> snapshot;
        lock (_lock) { snapshot = new List<Action>(_listeners); }
        foreach (var listener in snapshot)
        {
            try { listener(); } catch { }
        }
    }

    public void Dispose() => StopWatching();
}