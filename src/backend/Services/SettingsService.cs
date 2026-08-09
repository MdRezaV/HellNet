namespace Hell.Backend.Services;

public class SettingsService
{
    private static string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hell");

    private static string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    public virtual string? LoadSettings()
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

    public virtual void SaveSettings(string json)
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, json);
    }
}