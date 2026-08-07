using System.Text.Json;
using Hell.Backend.Database;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class ChatSessionService
{
    private const int MaxSessionsPerWorkspace = 100;

    private static readonly Random Rng = new();
    private const string Base36Chars = "0123456789abcdefghijklmnopqrstuvwxyz";

    private static string GenerateId()
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var chars = new char[7];
        for (int i = 0; i < 7; i++)
        {
            chars[i] = Base36Chars[Rng.Next(Base36Chars.Length)];
        }
        return $"chat-{timestamp}-{new string(chars)}";
    }

    public string CreateChatSession(
        string? workspacePath,
        string title,
        string messages,
        string fileStates = "[]",
        string expandedDirs = "[]",
        string dirStructureTag = "",
        string mode = "",
        string taskId = "",
        string messagesPreview = "")
    {
        using var conn = DbConnection.Create();
        string id = GenerateId();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO chat_sessions (id, workspace_path, title, messages, created_at, updated_at, file_states, expanded_dirs, dir_structure_tag, mode, task_id, messages_preview)
            VALUES (@id, @ws, @title, @messages, @created, @updated, @fs, @ed, @dst, @mode, @tid, @mp)";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@ws", (object?)workspacePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@title", title);
        cmd.Parameters.AddWithValue("@messages", messages);
        cmd.Parameters.AddWithValue("@created", now);
        cmd.Parameters.AddWithValue("@updated", now);
        cmd.Parameters.AddWithValue("@fs", fileStates);
        cmd.Parameters.AddWithValue("@ed", expandedDirs);
        cmd.Parameters.AddWithValue("@dst", dirStructureTag);
        cmd.Parameters.AddWithValue("@mode", mode);
        cmd.Parameters.AddWithValue("@tid", taskId);
        cmd.Parameters.AddWithValue("@mp", messagesPreview);
        cmd.ExecuteNonQuery();

        if (workspacePath != null)
        {
            using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM chat_sessions WHERE workspace_path = @ws";
            countCmd.Parameters.AddWithValue("@ws", workspacePath);
            long count = (long)countCmd.ExecuteScalar()!;

            if (count > MaxSessionsPerWorkspace)
            {
                int excess = (int)(count - MaxSessionsPerWorkspace);
                using var pruneCmd = conn.CreateCommand();
                pruneCmd.CommandText = @"
                    DELETE FROM chat_sessions WHERE id IN (
                        SELECT id FROM chat_sessions WHERE workspace_path = @ws ORDER BY updated_at ASC LIMIT @limit
                    )";
                pruneCmd.Parameters.AddWithValue("@ws", workspacePath);
                pruneCmd.Parameters.AddWithValue("@limit", excess);
                pruneCmd.ExecuteNonQuery();
            }
        }

        return id;
    }

    public void UpdateChatSession(
        string id,
        string title,
        string messages,
        string fileStates = "[]",
        string expandedDirs = "[]",
        string dirStructureTag = "",
        string mode = "",
        string taskId = "",
        string messagesPreview = "")
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE chat_sessions SET title = @title, messages = @messages, updated_at = @updated,
            file_states = @fs, expanded_dirs = @ed, dir_structure_tag = @dst, mode = @mode,
            task_id = @tid, messages_preview = @mp WHERE id = @id";
        cmd.Parameters.AddWithValue("@title", title);
        cmd.Parameters.AddWithValue("@messages", messages);
        cmd.Parameters.AddWithValue("@updated", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("@fs", fileStates);
        cmd.Parameters.AddWithValue("@ed", expandedDirs);
        cmd.Parameters.AddWithValue("@dst", dirStructureTag);
        cmd.Parameters.AddWithValue("@mode", mode);
        cmd.Parameters.AddWithValue("@tid", taskId);
        cmd.Parameters.AddWithValue("@mp", messagesPreview);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public List<ChatSession> GetChatSessions(string? workspacePath)
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();

        if (workspacePath != null)
        {
            cmd.CommandText = "SELECT id, workspace_path, title, created_at, updated_at, mode, task_id FROM chat_sessions WHERE workspace_path = @ws ORDER BY updated_at DESC";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
        }
        else
        {
            cmd.CommandText = "SELECT id, workspace_path, title, created_at, updated_at, mode, task_id FROM chat_sessions ORDER BY updated_at DESC";
        }

        var results = new List<ChatSession>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new ChatSession
            {
                Id = reader.GetString(0),
                WorkspacePath = reader.IsDBNull(1) ? null : reader.GetString(1),
                Title = reader.GetString(2),
                CreatedAt = reader.GetInt64(3),
                UpdatedAt = reader.GetInt64(4),
                Mode = reader.GetString(5),
                TaskId = reader.GetString(6)
            });
        }
        return results;
    }

    public List<ChatSession> SearchChatSessions(string? workspacePath, string query)
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        string pattern = $"%{query}%";

        if (workspacePath != null)
        {
            cmd.CommandText = @"
                SELECT id, workspace_path, title, created_at, updated_at, mode, task_id
                FROM chat_sessions
                WHERE workspace_path = @ws AND (title LIKE @q OR messages_preview LIKE @q)
                ORDER BY updated_at DESC";
            cmd.Parameters.AddWithValue("@ws", workspacePath);
        }
        else
        {
            cmd.CommandText = @"
                SELECT id, workspace_path, title, created_at, updated_at, mode, task_id
                FROM chat_sessions
                WHERE title LIKE @q OR messages_preview LIKE @q
                ORDER BY updated_at DESC";
        }
        cmd.Parameters.AddWithValue("@q", pattern);

        var results = new List<ChatSession>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new ChatSession
            {
                Id = reader.GetString(0),
                WorkspacePath = reader.IsDBNull(1) ? null : reader.GetString(1),
                Title = reader.GetString(2),
                CreatedAt = reader.GetInt64(3),
                UpdatedAt = reader.GetInt64(4),
                Mode = reader.GetString(5),
                TaskId = reader.GetString(6)
            });
        }
        return results;
    }

    public ChatSession? GetChatSession(string id)
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM chat_sessions WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        return new ChatSession
        {
            Id = reader.GetString(reader.GetOrdinal("id")),
            WorkspacePath = reader.IsDBNull(reader.GetOrdinal("workspace_path")) ? null : reader.GetString(reader.GetOrdinal("workspace_path")),
            Title = reader.GetString(reader.GetOrdinal("title")),
            Messages = reader.GetString(reader.GetOrdinal("messages")),
            CreatedAt = reader.GetInt64(reader.GetOrdinal("created_at")),
            UpdatedAt = reader.GetInt64(reader.GetOrdinal("updated_at")),
            FileStates = reader.GetString(reader.GetOrdinal("file_states")),
            ExpandedDirs = reader.GetString(reader.GetOrdinal("expanded_dirs")),
            DirStructureTag = reader.GetString(reader.GetOrdinal("dir_structure_tag")),
            Mode = reader.GetString(reader.GetOrdinal("mode")),
            TaskId = reader.GetString(reader.GetOrdinal("task_id")),
            MessagesPreview = reader.GetString(reader.GetOrdinal("messages_preview"))
        };
    }

    public void DeleteChatSession(string id)
    {
        using var conn = DbConnection.Create();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM chat_sessions WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void ClearAllData()
    {
        using var conn = DbConnection.Create();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM chat_sessions";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM file_states";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM expanded_dirs";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM workspaces";
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public static string ExtractPreview(string messagesJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(messagesJson);
            var parts = new List<string>();

            foreach (var msg in doc.RootElement.EnumerateArray())
            {
                if (msg.TryGetProperty("role", out var role) && role.GetString() == "user")
                {
                    if (msg.TryGetProperty("variants", out var variants) && variants.GetArrayLength() > 0)
                    {
                        var first = variants[0];
                        if (first.TryGetProperty("content", out var content))
                        {
                            parts.Add(content.GetString() ?? "");
                        }
                    }
                }
            }

            string joined = string.Join("\n", parts);
            return joined.Length > 500 ? joined[..500] : joined;
        }
        catch
        {
            return "";
        }
    }
}