using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.Data.Sqlite;

namespace Hell.Backend.Services;

public class WorkspaceService
{
    private const int MaxWorkspaces = 40;

    public static string NormalizeWorkspacePath(string path)
    {
        if (path.Length > 1 && (path.EndsWith('/') || path.EndsWith('\\')))
        {
            return path[..^1];
        }
        return path;
    }

    public static string ToRelative(string workspacePath, string absolutePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        if (!absolutePath.StartsWith(workspacePath, StringComparison.Ordinal))
        {
            return absolutePath;
        }
        if (absolutePath.Length != workspacePath.Length)
        {
            char nextChar = absolutePath[workspacePath.Length];
            if (nextChar != '/' && nextChar != '\\')
            {
                return absolutePath;
            }
        }
        string rel = absolutePath[workspacePath.Length..];
        if (rel.StartsWith('/') || rel.StartsWith('\\'))
        {
            rel = rel[1..];
        }
        return rel;
    }

    public void TouchWorkspace(string workspacePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO workspaces (path, last_opened) VALUES (@path, @ts)
            ON CONFLICT(path) DO UPDATE SET last_opened = excluded.last_opened";
        cmd.Parameters.AddWithValue("@path", workspacePath);
        cmd.Parameters.AddWithValue("@ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();

        // Prune to MaxWorkspaces
        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM workspaces";
        long count = (long)countCmd.ExecuteScalar()!;

        if (count > MaxWorkspaces)
        {
            int excess = (int)(count - MaxWorkspaces);
            using var oldestCmd = conn.CreateCommand();
            oldestCmd.CommandText = "SELECT path FROM workspaces ORDER BY last_opened ASC LIMIT @limit";
            oldestCmd.Parameters.AddWithValue("@limit", excess);

            var oldestPaths = new List<string>();
            using var reader = oldestCmd.ExecuteReader();
            while (reader.Read())
            {
                oldestPaths.Add(reader.GetString(0));
            }
            reader.Close();

            using var tx = conn.BeginTransaction();
            foreach (var p in oldestPaths)
            {
                using var delSessions = conn.CreateCommand();
                delSessions.Transaction = tx;
                delSessions.CommandText = "DELETE FROM chat_sessions WHERE workspace_path = @path";
                delSessions.Parameters.AddWithValue("@path", p);
                delSessions.ExecuteNonQuery();

                using var delWs = conn.CreateCommand();
                delWs.Transaction = tx;
                delWs.CommandText = "DELETE FROM workspaces WHERE path = @path";
                delWs.Parameters.AddWithValue("@path", p);
                delWs.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<(string Path, long LastOpened)> GetWorkspaces()
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT path, last_opened FROM workspaces ORDER BY last_opened DESC";

        var seen = new HashSet<string>();
        var result = new List<(string Path, long LastOpened)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string path = NormalizeWorkspacePath(reader.GetString(0));
            if (seen.Add(path))
            {
                result.Add((path, reader.GetInt64(1)));
            }
        }
        return result;
    }

    public string? GetLastWorkspace()
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT path FROM workspaces ORDER BY last_opened DESC LIMIT 1";
        var result = cmd.ExecuteScalar();
        return result as string;
    }

    public WorkspaceState GetWorkspaceState(string workspacePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();

        var state = new WorkspaceState();

        using var fileCmd = conn.CreateCommand();
        fileCmd.CommandText = "SELECT relative_path, tag FROM file_states WHERE workspace_path = @path";
        fileCmd.Parameters.AddWithValue("@path", workspacePath);
        using var fileReader = fileCmd.ExecuteReader();
        while (fileReader.Read())
        {
            state.FileStates.Add((fileReader.GetString(0), fileReader.GetString(1)));
        }
        fileReader.Close();

        using var dirCmd = conn.CreateCommand();
        dirCmd.CommandText = "SELECT relative_path FROM expanded_dirs WHERE workspace_path = @path";
        dirCmd.Parameters.AddWithValue("@path", workspacePath);
        using var dirReader = dirCmd.ExecuteReader();
        while (dirReader.Read())
        {
            state.ExpandedDirs.Add(dirReader.GetString(0));
        }

        return state;
    }

    public void SetFileState(string workspacePath, string absolutePath, string tag)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        string rel = ToRelative(workspacePath, absolutePath);
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO file_states (workspace_path, relative_path, tag) VALUES (@ws, @rel, @tag)
            ON CONFLICT(workspace_path, relative_path) DO UPDATE SET tag = excluded.tag";
        cmd.Parameters.AddWithValue("@ws", workspacePath);
        cmd.Parameters.AddWithValue("@rel", rel);
        cmd.Parameters.AddWithValue("@tag", tag);
        cmd.ExecuteNonQuery();
    }

    public void RemoveFileState(string workspacePath, string absolutePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        string rel = ToRelative(workspacePath, absolutePath);
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM file_states WHERE workspace_path = @ws AND relative_path = @rel";
        cmd.Parameters.AddWithValue("@ws", workspacePath);
        cmd.Parameters.AddWithValue("@rel", rel);
        cmd.ExecuteNonQuery();
    }

    public void BatchSetFileStates(string workspacePath, List<FileStateEntry> states)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var tx = conn.BeginTransaction();
        foreach (var entry in states)
        {
            string rel = ToRelative(workspacePath, entry.AbsolutePath);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO file_states (workspace_path, relative_path, tag) VALUES (@ws, @rel, @tag)
                ON CONFLICT(workspace_path, relative_path) DO UPDATE SET tag = excluded.tag";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
            cmd.Parameters.AddWithValue("@rel", rel);
            cmd.Parameters.AddWithValue("@tag", entry.Tag);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void BatchRemoveFileStates(string workspacePath, List<string> absolutePaths)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var tx = conn.BeginTransaction();
        foreach (var absolutePath in absolutePaths)
        {
            string rel = ToRelative(workspacePath, absolutePath);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM file_states WHERE workspace_path = @ws AND relative_path = @rel";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
            cmd.Parameters.AddWithValue("@rel", rel);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void ClearFileStates(string workspacePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM file_states WHERE workspace_path = @ws";
        cmd.Parameters.AddWithValue("@ws", workspacePath);
        cmd.ExecuteNonQuery();
    }

    public void SetDirExpanded(string workspacePath, string absolutePath, bool expanded)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        string rel = ToRelative(workspacePath, absolutePath);
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        if (expanded)
        {
            cmd.CommandText = "INSERT OR IGNORE INTO expanded_dirs (workspace_path, relative_path) VALUES (@ws, @rel)";
        }
        else
        {
            cmd.CommandText = "DELETE FROM expanded_dirs WHERE workspace_path = @ws AND relative_path = @rel";
        }
        cmd.Parameters.AddWithValue("@ws", workspacePath);
        cmd.Parameters.AddWithValue("@rel", rel);
        cmd.ExecuteNonQuery();
    }

    public void BatchSetDirExpanded(string workspacePath, List<DirExpandedEntry> entries)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var tx = conn.BeginTransaction();
        foreach (var entry in entries)
        {
            string rel = ToRelative(workspacePath, entry.AbsolutePath);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            if (entry.Expanded)
            {
                cmd.CommandText = "INSERT OR IGNORE INTO expanded_dirs (workspace_path, relative_path) VALUES (@ws, @rel)";
            }
            else
            {
                cmd.CommandText = "DELETE FROM expanded_dirs WHERE workspace_path = @ws AND relative_path = @rel";
            }
            cmd.Parameters.AddWithValue("@ws", workspacePath);
            cmd.Parameters.AddWithValue("@rel", rel);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void PruneWorkspaceState(string workspacePath, List<string> validFilePaths, List<string> validDirPaths)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        using var conn = DbConnection.Create();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DROP TABLE IF EXISTS temp_valid_files";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DROP TABLE IF EXISTS temp_valid_dirs";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "CREATE TEMP TABLE temp_valid_files (relative_path TEXT PRIMARY KEY)";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "CREATE TEMP TABLE temp_valid_dirs (relative_path TEXT PRIMARY KEY)";
            cmd.ExecuteNonQuery();
        }

        foreach (var path in validFilePaths)
        {
            string rel = ToRelative(workspacePath, path);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO temp_valid_files (relative_path) VALUES (@rel)";
            cmd.Parameters.AddWithValue("@rel", rel);
            cmd.ExecuteNonQuery();
        }

        foreach (var path in validDirPaths)
        {
            string rel = ToRelative(workspacePath, path);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO temp_valid_dirs (relative_path) VALUES (@rel)";
            cmd.Parameters.AddWithValue("@rel", rel);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                DELETE FROM file_states
                WHERE workspace_path = @ws
                AND relative_path NOT IN (SELECT relative_path FROM temp_valid_files)";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                DELETE FROM expanded_dirs
                WHERE workspace_path = @ws
                AND relative_path NOT IN (SELECT relative_path FROM temp_valid_dirs)";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DROP TABLE IF EXISTS temp_valid_files";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DROP TABLE IF EXISTS temp_valid_dirs";
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }
}