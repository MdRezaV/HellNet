namespace Hell.Backend.Services;

public class SettingsService
{
    private static string SettingsDir = AppPaths.DataDir;
    private static string SettingsPath = AppPaths.SettingsPath;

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