using Hell.Backend.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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

    private readonly SettingsService _settingsService;
    private readonly GraphifyRunner _graphifyRunner;
    private readonly GraphIndex _graphIndex;
    private readonly IServiceScopeFactory _scopeFactory;
    private Timer? _graphDebounceTimer;

    public FileWatcherService(IConfiguration configuration, IgnoreRuleService ignoreRuleService,
        NotificationHub hub, BlockVerificationService blockVerificationService,
        SettingsService settingsService, GraphifyRunner graphifyRunner, GraphIndex graphIndex,
        IServiceScopeFactory scopeFactory, ILogger<FileWatcherService> logger)
    {
        _hub = hub;
        _ignoreRuleService = ignoreRuleService;
        _blockVerificationService = blockVerificationService;
        _settingsService = settingsService;
        _graphifyRunner = graphifyRunner;
        _graphIndex = graphIndex;
        _scopeFactory = scopeFactory;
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
            _graphDebounceTimer?.Dispose();
            _graphDebounceTimer = null;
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
        if (rel.Equals("graphify-out", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("graphify-out/", StringComparison.OrdinalIgnoreCase))
            return true;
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

                ScheduleGraphUpdate();
            }, null, _debounceMs, Timeout.Infinite);
        }
    }

    private void ScheduleGraphUpdate()
    {
        int debounceMs;
        try
        {
            debounceMs = _settingsService.LoadGraphSettings().GraphDebounceMs;
        }
        catch
        {
            return;
        }

        if (debounceMs <= 0) return;
        string workspacePath = _workspacePath;
        if (string.IsNullOrEmpty(workspacePath)) return;
        if (!File.Exists(GraphIndex.GraphJsonPath(workspacePath))) return;

        lock (_lock)
        {
            _graphDebounceTimer?.Dispose();
            _graphDebounceTimer = new Timer(async _ =>
            {
                try
                {
                    long workspaceId;
                    using (IServiceScope scope = _scopeFactory.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
                        workspaceId = await db.Workspaces
                            .Where(w => w.Path == workspacePath)
                            .Select(w => w.Id)
                            .FirstOrDefaultAsync();
                    }

                    if (workspaceId <= 0) return;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool ok = await _graphifyRunner.RunUpdateAsync(workspacePath, workspaceId);
                    sw.Stop();
                    if (ok)
                    {
                        _graphIndex.Invalidate(workspacePath);
                        await _hub.BroadcastAsync(NotificationEvents.GraphUpdated,
                            new { workspaceId, success = true, durationMs = sw.ElapsedMilliseconds });
                    }
                    else
                    {
                        await _hub.BroadcastAsync(NotificationEvents.GraphUpdated,
                            new { workspaceId, success = false, durationMs = sw.ElapsedMilliseconds });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during graph update for {Path}", workspacePath);
                }
            }, null, debounceMs, Timeout.Infinite);
        }
    }
}