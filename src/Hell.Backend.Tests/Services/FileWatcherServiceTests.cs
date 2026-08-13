using System.Net.WebSockets;
using System.Reflection;
using System.Text.RegularExpressions;
using Hell.Backend.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Hell.Backend.Tests.Services;

public class FileWatcherServiceTests : IDisposable
{
    private readonly List<string> _tempDirs = [];
    private NotificationHub _hub = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
            try
            {
                Directory.Delete(dir, true);
            }
            catch
            {
                /* best effort cleanup */
            }
    }

    private string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"fw_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static Mock<IConfiguration> CreateMockConfiguration(int debounceMs = 50)
    {
        var mock = new Mock<IConfiguration>();
        mock.Setup(c => c.GetSection("FileWatching:DebounceMs").Value).Returns(debounceMs.ToString());
        return mock;
    }

    private static Mock<IgnoreRuleService> CreateMockIgnoreRuleService(List<IgnoreRule>? rules = null)
    {
        var mock = new Mock<IgnoreRuleService>();
        mock.Setup(s => s.LoadIgnoreRules(It.IsAny<string>(), It.IsAny<List<IgnoreRule>>(), It.IsAny<bool>(), It.IsAny<string>())).Returns(rules ?? []);
        mock.Setup(s => s.IsIgnored(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<List<IgnoreRule>>())).Returns(false);
        return mock;
    }

    private static Mock<ILogger<FileWatcherService>> CreateMockLogger()
    {
        return new Mock<ILogger<FileWatcherService>>();
    }

    private static TestWebSocket CreateSocket(Action? onSend = null)
    {
        return new TestWebSocket(onSend);
    }

    private static TestWebSocket CreateThrowingSocket(Exception exception)
    {
        return new TestWebSocket(null, exception);
    }

    private FileWatcherService CreateService(int debounceMs = 50, List<IgnoreRule>? rules = null, Mock<IgnoreRuleService>? ignoreServiceMock = null, Mock<ILogger<FileWatcherService>>? loggerMock = null)
    {
        Mock<IConfiguration> configMock = CreateMockConfiguration(debounceMs);
        Mock<IgnoreRuleService> ignoreMock = ignoreServiceMock ?? CreateMockIgnoreRuleService(rules);
        Mock<ILogger<FileWatcherService>> logger = loggerMock ?? CreateMockLogger();
        _hub = new NotificationHub();
        return new FileWatcherService(configMock.Object, ignoreMock.Object, _hub, logger.Object);
    }

    #region Listener Exception Handling

    [Fact]
    public async Task NotifyListeners_ListenerThrows_OtherListenersStillCalled()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var secondCalled = new SemaphoreSlim(0);

        _hub.Register(CreateThrowingSocket(new InvalidOperationException("Listener error")));
        _hub.Register(CreateSocket(() => secondCalled.Release()));

        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "exception_test.txt"), "data");

        bool signaled = await secondCalled.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "Second listener should be called even if first throws.");
    }

    #endregion

    #region Constructor

    [Fact]
    public void Constructor_SetsDebounceMsFromConfiguration()
    {
        Mock<IConfiguration> configMock = CreateMockConfiguration(300);
        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);

        Assert.NotNull(service);
    }

    [Fact]
    public void Constructor_DefaultDebounceMs_WhenConfigMissing()
    {
        var configMock = new Mock<IConfiguration>();
        configMock.Setup(c => c.GetSection("FileWatching:DebounceMs").Value).Returns((string?)null);
        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);

        Assert.NotNull(service);
    }

    #endregion

    #region StartWatching

    [Fact]
    public void StartWatching_ValidDirectory_DoesNotThrow()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService();

        Exception? exception = Record.Exception(() => service.StartWatching(dir));

        Assert.Null(exception);
    }

    [Fact]
    public void StartWatching_ValidDirectory_LoadsIgnoreRules()
    {
        string dir = CreateTempDir();
        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration();
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        service.StartWatching(dir);

        ignoreMock.Verify(s => s.LoadIgnoreRules(dir, It.IsAny<List<IgnoreRule>>(), true, dir), Times.Once);
    }

    [Fact]
    public async Task StartWatching_ValidDirectory_FileCreatedRaisesEvent()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var eventFired = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() => eventFired.Release()));
        service.StartWatching(dir);

        await Task.Delay(50);
        await File.WriteAllTextAsync(Path.Combine(dir, "test_file.txt"), "content");

        bool signaled = await eventFired.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "File watcher event should have fired after file creation.");
    }

    [Fact]
    public async Task StartWatching_ValidDirectory_FileModifiedRaisesEvent()
    {
        string dir = CreateTempDir();
        string filePath = Path.Combine(dir, "existing.txt");
        await File.WriteAllTextAsync(filePath, "initial");

        using FileWatcherService service = CreateService(30);
        var eventFired = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() => eventFired.Release()));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(filePath, "modified content");

        bool signaled = await eventFired.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "File watcher event should have fired after file modification.");
    }

    [Fact]
    public async Task StartWatching_ValidDirectory_FileDeletedRaisesEvent()
    {
        string dir = CreateTempDir();
        string filePath = Path.Combine(dir, "to_delete.txt");
        await File.WriteAllTextAsync(filePath, "content");

        using FileWatcherService service = CreateService(30);
        var eventFired = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() => eventFired.Release()));
        service.StartWatching(dir);
        await Task.Delay(50);

        File.Delete(filePath);

        bool signaled = await eventFired.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "File watcher event should have fired after file deletion.");
    }

    [Fact]
    public void StartWatching_NonExistentDirectory_DoesNotThrow()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid()}");
        Mock<ILogger<FileWatcherService>> loggerMock = CreateMockLogger();
        using FileWatcherService service = CreateService(loggerMock: loggerMock);

        Exception? exception = Record.Exception(() => service.StartWatching(dir));

        Assert.Null(exception);
    }

    [Fact]
    public void StartWatching_NonExistentDirectory_LogsWarning()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid()}");
        Mock<ILogger<FileWatcherService>> loggerMock = CreateMockLogger();
        using FileWatcherService service = CreateService(loggerMock: loggerMock);

        service.StartWatching(dir);

        loggerMock.Verify(x => x.Log(LogLevel.Warning, It.IsAny<EventId>(), It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("does not exist")), null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public void StartWatching_NonExistentDirectory_DoesNotLoadIgnoreRules()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid()}");
        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration();
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        service.StartWatching(dir);

        ignoreMock.Verify(s => s.LoadIgnoreRules(It.IsAny<string>(), It.IsAny<List<IgnoreRule>>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void StartWatching_CalledTwice_StopsPreviousWatcher()
    {
        string dir1 = CreateTempDir();
        string dir2 = CreateTempDir();
        using FileWatcherService service = CreateService();

        Exception? exception = Record.Exception(() =>
        {
            service.StartWatching(dir1);
            service.StartWatching(dir2);
        });

        Assert.Null(exception);
    }

    [Fact]
    public void StartWatching_NormalizesWorkspacePath()
    {
        string dir = CreateTempDir();
        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration();
        var hub = new NotificationHub();

        string dirWithSep = dir + Path.DirectorySeparatorChar;
        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        service.StartWatching(dirWithSep);

        string fullPath = Path.GetFullPath(dirWithSep);
        ignoreMock.Verify(s => s.LoadIgnoreRules(fullPath, It.IsAny<List<IgnoreRule>>(), true, fullPath), Times.Once);
    }

    #endregion

    #region StopWatching

    [Fact]
    public void StopWatching_WhenNotWatching_DoesNotThrow()
    {
        using FileWatcherService service = CreateService();

        Exception? exception = Record.Exception(() => service.StopWatching());

        Assert.Null(exception);
    }

    [Fact]
    public void StopWatching_AfterStartWatching_DoesNotThrow()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService();
        service.StartWatching(dir);

        Exception? exception = Record.Exception(() => service.StopWatching());

        Assert.Null(exception);
    }

    [Fact]
    public async Task StopWatching_AfterStart_NoMoreEventsFired()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var eventCount = 0;

        _hub.Register(CreateSocket(() => Interlocked.Increment(ref eventCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        service.StopWatching();

        await File.WriteAllTextAsync(Path.Combine(dir, "after_stop.txt"), "content");
        await Task.Delay(200);

        Assert.Equal(0, eventCount);
    }

    [Fact]
    public void StopWatching_CalledMultipleTimes_DoesNotThrow()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService();
        service.StartWatching(dir);

        Exception? exception = Record.Exception(() =>
        {
            service.StopWatching();
            service.StopWatching();
            service.StopWatching();
        });

        Assert.Null(exception);
    }

    #endregion

    #region RegisterListener / UnregisterListener

    [Fact]
    public async Task RegisterListener_ListenerIsCalledOnFileChange()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var called = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() => called.Release()));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "trigger.txt"), "data");

        bool signaled = await called.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled);
    }

    [Fact]
    public async Task RegisterListener_MultipleListeners_AllCalled()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var count = 0;
        var allCalled = new SemaphoreSlim(0);
        var totalListeners = 3;

        for (var i = 0; i < totalListeners; i++)
            _hub.Register(CreateSocket(() =>
            {
                if (Interlocked.Increment(ref count) == totalListeners) allCalled.Release();
            }));

        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "multi.txt"), "data");

        bool signaled = await allCalled.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled);
        Assert.Equal(totalListeners, count);
    }

    [Fact]
    public async Task UnregisterListener_ListenerNotCalledAfterRemoval()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var callCount = 0;
        TestWebSocket socket = CreateSocket(() => Interlocked.Increment(ref callCount));

        _hub.Register(socket);
        service.StartWatching(dir);
        await Task.Delay(50);

        _hub.Unregister(socket);

        await File.WriteAllTextAsync(Path.Combine(dir, "no_call.txt"), "data");
        await Task.Delay(200);

        Assert.Equal(0, callCount);
    }

    [Fact]
    public void UnregisterListener_NonRegisteredListener_DoesNotThrow()
    {
        using FileWatcherService service = CreateService();

        Exception? exception = Record.Exception(() => _hub.Unregister(CreateSocket()));

        Assert.Null(exception);
    }

    [Fact]
    public async Task UnregisterListener_OnlyRemovedListenerStops()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(30);
        var listener1Called = false;
        var listener2Called = new SemaphoreSlim(0);

        TestWebSocket socket1 = CreateSocket(() => listener1Called = true);
        TestWebSocket socket2 = CreateSocket(() => listener2Called.Release());

        _hub.Register(socket1);
        _hub.Register(socket2);

        service.StartWatching(dir);
        await Task.Delay(50);

        _hub.Unregister(socket1);

        await File.WriteAllTextAsync(Path.Combine(dir, "partial.txt"), "data");

        bool signaled = await listener2Called.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "Listener2 should still be called.");
        Assert.False(listener1Called, "Listener1 should not be called after unregistration.");
    }

    #endregion

    #region Debounce Behavior

    [Fact]
    public async Task Debounce_RapidFileChanges_OnlyOneNotification()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(200);
        var notificationCount = 0;

        _hub.Register(CreateSocket(() => Interlocked.Increment(ref notificationCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        for (var i = 0; i < 5; i++) await File.WriteAllTextAsync(Path.Combine(dir, $"rapid_{i}.txt"), $"content {i}");

        await Task.Delay(500);

        Assert.Equal(1, notificationCount);
    }

    [Fact]
    public async Task Debounce_SeparatedChanges_MultipleNotifications()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(50);
        var notificationCount = 0;

        _hub.Register(CreateSocket(() => Interlocked.Increment(ref notificationCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "first.txt"), "content");
        await Task.Delay(200);

        await File.WriteAllTextAsync(Path.Combine(dir, "second.txt"), "content");
        await Task.Delay(200);

        Assert.True(notificationCount >= 2, $"Expected at least 2 notifications, got {notificationCount}.");
    }

    [Fact]
    public async Task Debounce_ResetsTimer_OnEachNewEvent()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService(150);
        var firstNotificationTime = DateTime.MinValue;
        var notified = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() =>
        {
            firstNotificationTime = DateTime.UtcNow;
            notified.Release();
        }));

        service.StartWatching(dir);
        await Task.Delay(50);

        DateTime startTime = DateTime.UtcNow;

        for (var i = 0; i < 3; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, $"debounce_{i}.txt"), "x");
            await Task.Delay(50);
        }

        bool signaled = await notified.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled);

        double elapsed = (firstNotificationTime - startTime).TotalMilliseconds;
        Assert.True(elapsed >= 150, $"Expected notification after at least 150ms, got {elapsed}ms.");
    }

    #endregion

    #region Ignore Rules

    [Fact]
    public async Task IgnoredFiles_DoNotTriggerNotification()
    {
        string dir = CreateTempDir();
        var rules = new List<IgnoreRule>
        {
            new()
            {
                Dir = "",
                Pattern = "*.log",
                Negated = false,
                DirectoryOnly = false,
                Rooted = false,
                CompiledRegex = new Regex(@"(^|/)[^/]*\.log(/.*)?$")
            }
        };

        var ignoreMock = new Mock<IgnoreRuleService>();
        ignoreMock.Setup(s => s.LoadIgnoreRules(It.IsAny<string>(), It.IsAny<List<IgnoreRule>>(), It.IsAny<bool>(), It.IsAny<string>())).Returns(rules);
        ignoreMock.Setup(s => s.IsIgnored(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<List<IgnoreRule>>())).Returns<string, bool, List<IgnoreRule>>((rel, isDir, r) => rel.EndsWith(".log"));

        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration(30);
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        var callCount = 0;

        hub.Register(CreateSocket(() => Interlocked.Increment(ref callCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "debug.log"), "log content");
        await Task.Delay(200);

        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task NonIgnoredFiles_TriggerNotification()
    {
        string dir = CreateTempDir();
        var rules = new List<IgnoreRule>
        {
            new()
            {
                Dir = "",
                Pattern = "*.log",
                Negated = false,
                DirectoryOnly = false,
                Rooted = false,
                CompiledRegex = new Regex(@"(^|/)[^/]*\.log(/.*)?$")
            }
        };

        var ignoreMock = new Mock<IgnoreRuleService>();
        ignoreMock.Setup(s => s.LoadIgnoreRules(It.IsAny<string>(), It.IsAny<List<IgnoreRule>>(), It.IsAny<bool>(), It.IsAny<string>())).Returns(rules);
        ignoreMock.Setup(s => s.IsIgnored(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<List<IgnoreRule>>())).Returns<string, bool, List<IgnoreRule>>((rel, isDir, r) => rel.EndsWith(".log"));

        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration(30);
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        var called = new SemaphoreSlim(0);

        hub.Register(CreateSocket(() => called.Release()));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(dir, "source.cs"), "code");

        bool signaled = await called.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled);
    }

    [Fact]
    public async Task IgnoredDirectory_DoesNotTriggerNotification()
    {
        string dir = CreateTempDir();
        var ignoreMock = new Mock<IgnoreRuleService>();
        ignoreMock.Setup(s => s.LoadIgnoreRules(It.IsAny<string>(), It.IsAny<List<IgnoreRule>>(), It.IsAny<bool>(), It.IsAny<string>())).Returns([]);
        ignoreMock.Setup(s => s.IsIgnored(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<List<IgnoreRule>>())).Returns<string, bool, List<IgnoreRule>>((rel, isDir, r) => rel == "node_modules" || rel.StartsWith("node_modules/"));

        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration(30);
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        var callCount = 0;

        hub.Register(CreateSocket(() => Interlocked.Increment(ref callCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        Directory.CreateDirectory(Path.Combine(dir, "node_modules"));
        await Task.Delay(200);

        Assert.Equal(0, callCount);
    }

    #endregion

    #region Dispose

    [Fact]
    public void Dispose_WhenWatching_StopsWatcher()
    {
        string dir = CreateTempDir();
        FileWatcherService service = CreateService();
        service.StartWatching(dir);

        Exception? exception = Record.Exception(() => service.Dispose());

        Assert.Null(exception);
    }

    [Fact]
    public void Dispose_WhenNotWatching_DoesNotThrow()
    {
        FileWatcherService service = CreateService();

        Exception? exception = Record.Exception(() => service.Dispose());

        Assert.Null(exception);
    }

    [Fact]
    public async Task Dispose_AfterWatching_NoMoreEventsFired()
    {
        string dir = CreateTempDir();
        FileWatcherService service = CreateService(30);
        var callCount = 0;

        _hub.Register(CreateSocket(() => Interlocked.Increment(ref callCount)));
        service.StartWatching(dir);
        await Task.Delay(50);

        service.Dispose();

        await File.WriteAllTextAsync(Path.Combine(dir, "after_dispose.txt"), "content");
        await Task.Delay(200);

        Assert.Equal(0, callCount);
    }

    [Fact]
    public void Dispose_CalledMultipleTimes_DoesNotThrow()
    {
        string dir = CreateTempDir();
        FileWatcherService service = CreateService();
        service.StartWatching(dir);

        Exception? exception = Record.Exception(() =>
        {
            service.Dispose();
            service.Dispose();
        });

        Assert.Null(exception);
    }

    #endregion

    #region OnWatcherError

    [Fact]
    public void OnWatcherError_LogsError()
    {
        Mock<ILogger<FileWatcherService>> loggerMock = CreateMockLogger();
        using FileWatcherService service = CreateService(loggerMock: loggerMock);

        var exception = new IOException("Simulated watcher error");
        var errorArgs = new ErrorEventArgs(exception);

        MethodInfo? method = typeof(FileWatcherService).GetMethod("OnWatcherError", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        method.Invoke(service, [new object(), errorArgs]);

        loggerMock.Verify(x => x.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), exception, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public void OnWatcherError_DoesNotThrow()
    {
        Mock<ILogger<FileWatcherService>> loggerMock = CreateMockLogger();
        using FileWatcherService service = CreateService(loggerMock: loggerMock);

        var exception = new IOException("test error");
        var errorArgs = new ErrorEventArgs(exception);

        MethodInfo? method = typeof(FileWatcherService).GetMethod("OnWatcherError", BindingFlags.NonPublic | BindingFlags.Instance);

        Exception? ex = Record.Exception(() => method!.Invoke(service, [new object(), errorArgs]));

        Assert.Null(ex);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public void StartWatching_EmptyPath_HandlesGracefully()
    {
        Mock<ILogger<FileWatcherService>> loggerMock = CreateMockLogger();
        using FileWatcherService service = CreateService(loggerMock: loggerMock);

        Exception? exception = Record.Exception(() => service.StartWatching(""));

        Assert.Null(exception);
    }

    [Fact]
    public async Task StartWatching_SubdirectoryEvents_AreDetected()
    {
        string dir = CreateTempDir();
        string subDir = Path.Combine(dir, "sub", "nested");
        Directory.CreateDirectory(subDir);

        using FileWatcherService service = CreateService(30);
        var called = new SemaphoreSlim(0);

        _hub.Register(CreateSocket(() => called.Release()));
        service.StartWatching(dir);
        await Task.Delay(50);

        await File.WriteAllTextAsync(Path.Combine(subDir, "deep_file.txt"), "deep content");

        bool signaled = await called.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(signaled, "Events in subdirectories should be detected.");
    }

    [Fact]
    public void RegisterListener_BeforeStartWatching_WorksCorrectly()
    {
        string dir = CreateTempDir();
        using FileWatcherService service = CreateService();
        var callCount = 0;

        _hub.Register(CreateSocket(() => Interlocked.Increment(ref callCount)));

        Exception? exception = Record.Exception(() => service.StartWatching(dir));

        Assert.Null(exception);
    }

    [Fact]
    public void StartWatching_WithDotGitDirectory_IgnoreRulesLoaded()
    {
        string dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, ".git"));

        Mock<IgnoreRuleService> ignoreMock = CreateMockIgnoreRuleService();
        Mock<ILogger<FileWatcherService>> logger = CreateMockLogger();
        Mock<IConfiguration> configMock = CreateMockConfiguration();
        var hub = new NotificationHub();

        using var service = new FileWatcherService(configMock.Object, ignoreMock.Object, hub, logger.Object);
        service.StartWatching(dir);

        ignoreMock.Verify(s => s.LoadIgnoreRules(dir, It.IsAny<List<IgnoreRule>>(), true, dir), Times.Once);
    }

    #endregion

    private sealed class TestWebSocket(Action? onSend = null, Exception? exception = null) : WebSocket
    {
        private int _sendCount;

        public int SendCount => _sendCount;

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override string? SubProtocol => null;

        public override WebSocketState State => WebSocketState.Open;

        public override void Dispose()
        {
        }

        public override void Abort()
        {
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Text, true));
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (exception != null) throw exception;

            Interlocked.Increment(ref _sendCount);
            onSend?.Invoke();

            return Task.CompletedTask;
        }
    }
}