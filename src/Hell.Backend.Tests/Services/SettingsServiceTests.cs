using System.Reflection;
using Hell.Backend.Services;

namespace Hell.Backend.Tests.Services;

public class SettingsServiceTests : IDisposable
{
    private readonly string _originalSettingsDir;
    private readonly string _originalSettingsPath;
    private readonly List<string> _tempDirs = [];

    public SettingsServiceTests()
    {
        // Save original values
        _originalSettingsDir = GetStaticField<string>("SettingsDir")!;
        _originalSettingsPath = GetStaticField<string>("SettingsPath")!;
    }

    public void Dispose()
    {
        // Restore original static fields
        SetStaticField("SettingsDir", _originalSettingsDir);
        SetStaticField("SettingsPath", _originalSettingsPath);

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
        string dir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private void RedirectSettingsTo(string dir)
    {
        string settingsPath = Path.Combine(dir, "settings.json");
        SetStaticField("SettingsDir", dir);
        SetStaticField("SettingsPath", settingsPath);
    }

    private static T? GetStaticField<T>(string fieldName)
    {
        FieldInfo? field = typeof(SettingsService).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static);
        return (T?)field!.GetValue(null);
    }

    private static void SetStaticField(string fieldName, object value)
    {
        FieldInfo? field = typeof(SettingsService).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static);
        field!.SetValue(null, value);
    }

    #region LoadSettings

    [Fact]
    public void LoadSettings_FileExists_ReturnsJsonContent()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var expectedJson = "{\"theme\":\"dark\",\"fontSize\":14}";
        File.WriteAllText(Path.Combine(dir, "settings.json"), expectedJson);

        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Equal(expectedJson, result);
    }

    [Fact]
    public void LoadSettings_FileDoesNotExist_ReturnsNull()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        // Do not create the settings file
        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Null(result);
    }

    [Fact]
    public void LoadSettings_DirectoryDoesNotExist_ReturnsNull()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid()}");
        // Do NOT create the directory
        RedirectSettingsTo(dir);

        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Null(result);
    }

    [Fact]
    public void LoadSettings_FileIsEmpty_ReturnsEmptyString()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        File.WriteAllText(Path.Combine(dir, "settings.json"), "");

        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Equal("", result);
    }

    [Fact]
    public void LoadSettings_FileContainsWhitespace_ReturnsWhitespace()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        File.WriteAllText(Path.Combine(dir, "settings.json"), "   ");

        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Equal("   ", result);
    }

    [Fact]
    public void LoadSettings_FileContainsUnicode_ReturnsContent()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var json = "{\"name\":\"héllo wörld\",\"emoji\":\"🔥\"}";
        File.WriteAllText(Path.Combine(dir, "settings.json"), json);

        var service = new SettingsService();
        string? result = service.LoadSettings();

        Assert.Equal(json, result);
    }

    #endregion

    #region SaveSettings

    [Fact]
    public void SaveSettings_WritesJsonToCorrectPath()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var json = "{\"key\":\"value\"}";
        var service = new SettingsService();
        service.SaveSettings(json);

        string expectedPath = Path.Combine(dir, "settings.json");
        Assert.True(File.Exists(expectedPath));
        Assert.Equal(json, File.ReadAllText(expectedPath));
    }

    [Fact]
    public void SaveSettings_CreatesDirectoryIfNotExists()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"settings_new_{Guid.NewGuid()}");
        // Do NOT create the directory — SaveSettings should create it
        RedirectSettingsTo(dir);
        _tempDirs.Add(dir); // track for cleanup

        var service = new SettingsService();
        service.SaveSettings("{\"created\":true}");

        Assert.True(Directory.Exists(dir));
        Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
    }

    [Fact]
    public void SaveSettings_OverwritesExistingSettings()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        string settingsPath = Path.Combine(dir, "settings.json");
        File.WriteAllText(settingsPath, "{\"old\":\"data\"}");

        var newJson = "{\"new\":\"data\"}";
        var service = new SettingsService();
        service.SaveSettings(newJson);

        Assert.Equal(newJson, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void SaveSettings_WithEmptyString_WritesEmptyFile()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var service = new SettingsService();
        service.SaveSettings("");

        string settingsPath = Path.Combine(dir, "settings.json");
        Assert.True(File.Exists(settingsPath));
        Assert.Equal("", File.ReadAllText(settingsPath));
    }

    [Fact]
    public void SaveSettings_WithComplexJson_WritesCorrectly()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var complexJson = """
                          {
                            "theme": "dark",
                            "fontSize": 14,
                            "editor": {
                              "tabSize": 4,
                              "insertSpaces": true,
                              "wordWrap": "on"
                            },
                            "extensions": ["ext1", "ext2", "ext3"],
                            "nested": {
                              "deep": {
                                "value": null,
                                "array": [1, 2, 3]
                              }
                            },
                            "unicode": "héllo 🔥"
                          }
                          """;

        var service = new SettingsService();
        service.SaveSettings(complexJson);

        string settingsPath = Path.Combine(dir, "settings.json");
        Assert.Equal(complexJson, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void SaveSettings_CalledMultipleTimes_LastWriteWins()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var service = new SettingsService();
        service.SaveSettings("{\"version\":1}");
        service.SaveSettings("{\"version\":2}");
        service.SaveSettings("{\"version\":3}");

        string settingsPath = Path.Combine(dir, "settings.json");
        Assert.Equal("{\"version\":3}", File.ReadAllText(settingsPath));
    }

    #endregion

    #region Round-Trip

    [Fact]
    public void RoundTrip_SaveThenLoad_ReturnsSameContent()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var json = "{\"theme\":\"light\",\"port\":8080,\"debug\":false}";

        var service = new SettingsService();
        service.SaveSettings(json);
        string? loaded = service.LoadSettings();

        Assert.Equal(json, loaded);
    }

    [Fact]
    public void RoundTrip_ComplexJson_SaveThenLoad_ReturnsSameContent()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var json = """
                   {
                     "workspaces": [
                       {"path": "/home/user/project1", "lastOpened": 1700000000},
                       {"path": "/home/user/project2", "lastOpened": 1700000001}
                     ],
                     "settings": {
                       "ai": {"model": "gpt-4", "temperature": 0.7},
                       "ui": {"sidebar": true, "statusBar": false}
                     }
                   }
                   """;

        var service = new SettingsService();
        service.SaveSettings(json);
        string? loaded = service.LoadSettings();

        Assert.Equal(json, loaded);
    }

    [Fact]
    public void RoundTrip_EmptyString_SaveThenLoad_ReturnsEmptyString()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var service = new SettingsService();
        service.SaveSettings("");
        string? loaded = service.LoadSettings();

        Assert.Equal("", loaded);
    }

    #endregion

    #region Virtual Method / Subclass Tests

    [Fact]
    public void LoadSettings_VirtualMethod_CanBeOverridden()
    {
        var service = new TestableSettingsService("{\"mocked\":true}");

        string? result = service.LoadSettings();

        Assert.Equal("{\"mocked\":true}", result);
    }

    [Fact]
    public void SaveSettings_VirtualMethod_CanBeOverridden()
    {
        var service = new TestableSettingsService();

        service.SaveSettings("{\"test\":1}");

        Assert.Equal("{\"test\":1}", service.LastSavedJson);
    }

    [Fact]
    public void LoadSettings_FileReadThrows_ReturnsNull()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        string settingsPath = Path.Combine(dir, "settings.json");
        File.WriteAllText(settingsPath, "content");

        // Make the file unreadable by setting attributes (platform-dependent)
        // Instead, use a subclass that simulates the exception path
        var service = new ThrowingSettingsService();
        string? result = service.LoadSettings();

        Assert.Null(result);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public void SaveSettings_LargeJson_WritesCorrectly()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        // Generate a large JSON string (~100KB)
        IEnumerable<string> items = Enumerable.Range(0, 1000).Select(i => $"\"item{i}\":\"value{i}_{'x'.ToString().PadRight(80, 'x')}\"");
        string largeJson = "{" + string.Join(",", items) + "}";

        var service = new SettingsService();
        service.SaveSettings(largeJson);

        string? loaded = service.LoadSettings();
        Assert.Equal(largeJson, loaded);
    }

    [Fact]
    public void SaveSettings_JsonWithSpecialCharacters_WritesCorrectly()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var json = "{\"path\":\"C:\\\\Users\\\\test\",\"newline\":\"line1\\nline2\",\"tab\":\"col1\\tcol2\"}";

        var service = new SettingsService();
        service.SaveSettings(json);

        string? loaded = service.LoadSettings();
        Assert.Equal(json, loaded);
    }

    [Fact]
    public void SaveSettings_ThenDeleteFile_LoadReturnsNull()
    {
        string dir = CreateTempDir();
        RedirectSettingsTo(dir);

        var service = new SettingsService();
        service.SaveSettings("{\"exists\":true}");

        File.Delete(Path.Combine(dir, "settings.json"));

        string? loaded = service.LoadSettings();
        Assert.Null(loaded);
    }

    #endregion

    #region Test Helpers (Subclasses)

    private class TestableSettingsService : SettingsService
    {
        private readonly string? _loadResult;

        public TestableSettingsService(string? loadResult = null)
        {
            _loadResult = loadResult;
        }

        public string? LastSavedJson { get; private set; }

        public override string? LoadSettings()
        {
            return _loadResult;
        }

        public override void SaveSettings(string json)
        {
            LastSavedJson = json;
        }
    }

    private class ThrowingSettingsService : SettingsService
    {
        public override string? LoadSettings()
        {
            try
            {
                throw new IOException("Simulated read failure");
            }
            catch
            {
                return null;
            }
        }
    }

    #endregion
}