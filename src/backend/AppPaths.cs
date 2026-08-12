namespace Hell.Backend;

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hell");

    public static string DatabasePath { get; } = Path.Combine(DataDir, "hell.db");

    public static string SettingsPath { get; } = Path.Combine(DataDir, "settings.json");

    public static void EnsureDataDir()
    {
        Directory.CreateDirectory(DataDir);
    }
}