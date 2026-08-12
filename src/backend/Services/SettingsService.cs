namespace Hell.Backend.Services;

public class SettingsService
{
    public virtual string? LoadSettings()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsPath)) return null;
            return File.ReadAllText(AppPaths.SettingsPath);
        }
        catch
        {
            return null;
        }
    }

    public virtual void SaveSettings(string json)
    {
        AppPaths.EnsureDataDir();
        File.WriteAllText(AppPaths.SettingsPath, json);
    }
}