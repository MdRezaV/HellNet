namespace Hell.Backend.Services;

public class SettingsService
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hell");

    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    public string? LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return File.ReadAllText(SettingsPath);
        }
        catch
        {
            return null;
        }
    }

    public void SaveSettings(string json)
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, json);
    }
}