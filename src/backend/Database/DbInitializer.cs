using Microsoft.Data.Sqlite;

namespace Hell.Backend.Database;

public static class DbInitializer
{
    private const int SchemaVersion = 8;

    public static void Initialize(IConfiguration configuration)
    {
        var dbPath = configuration["Database:Path"] ?? "hell.db";
        var connectionString = $"Data Source={dbPath}";
        DbConnection.SetConnectionString(connectionString);

        using var connection = DbConnection.Create();

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode = WAL;";
            cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_keys = ON;";
            cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA busy_timeout = 5000;";
            cmd.ExecuteNonQuery();
        }

        int storedVersion;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version;";
            storedVersion = Convert.ToInt32(cmd.ExecuteScalar());
        }

        if (storedVersion != SchemaVersion)
        {
            DropAllTables(connection);

            using var versionCmd = connection.CreateCommand();
            versionCmd.CommandText = $"PRAGMA user_version = {SchemaVersion};";
            versionCmd.ExecuteNonQuery();
        }

        CreateTables(connection);
    }

    private static void CreateTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS workspaces
            (
                path TEXT PRIMARY KEY,
                last_opened INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS file_states
            (
                workspace_path TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                tag TEXT NOT NULL,
                PRIMARY KEY (workspace_path, relative_path),
                FOREIGN KEY (workspace_path) REFERENCES workspaces (path) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS expanded_dirs
            (
                workspace_path TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                PRIMARY KEY (workspace_path, relative_path),
                FOREIGN KEY (workspace_path) REFERENCES workspaces (path) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS chat_sessions
            (
                id TEXT PRIMARY KEY,
                workspace_path TEXT,
                title TEXT NOT NULL,
                messages TEXT NOT NULL,
                created_at INTEGER NOT NULL,
                updated_at INTEGER NOT NULL,
                file_states TEXT NOT NULL DEFAULT '[]',
                expanded_dirs TEXT NOT NULL DEFAULT '[]',
                dir_structure_tag TEXT NOT NULL DEFAULT '',
                mode TEXT NOT NULL DEFAULT '',
                task_id TEXT NOT NULL DEFAULT '',
                messages_preview TEXT NOT NULL DEFAULT ''
            );

            CREATE INDEX IF NOT EXISTS idx_chat_sessions_ws_updated
                ON chat_sessions(workspace_path, updated_at);

            CREATE INDEX IF NOT EXISTS idx_chat_sessions_updated
                ON chat_sessions(updated_at);
        ";
        cmd.ExecuteNonQuery();
    }

    private static void DropAllTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            DROP TABLE IF EXISTS chat_sessions;
            DROP TABLE IF EXISTS expanded_dirs;
            DROP TABLE IF EXISTS file_states;
            DROP TABLE IF EXISTS workspaces;
        ";
        cmd.ExecuteNonQuery();
    }
}