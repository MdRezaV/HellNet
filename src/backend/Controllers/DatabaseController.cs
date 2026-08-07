using System.Text.Json;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Hell.Backend.Controllers;

public static class DatabaseController
{
    // Request DTOs
    public record TouchWorkspaceRequest(string Path);
    public record SetFileStateRequest(string WorkspacePath, string AbsolutePath, string Tag);
    public record RemoveFileStateRequest(string WorkspacePath, string AbsolutePath);
    public record BatchSetFileStatesRequest(string WorkspacePath, List<FileStateEntryDto> States);
    public record FileStateEntryDto(string AbsolutePath, string Tag);
    public record BatchRemoveFileStatesRequest(string WorkspacePath, List<string> AbsolutePaths);
    public record ClearFileStatesRequest(string WorkspacePath);
    public record SetDirExpandedRequest(string WorkspacePath, string AbsolutePath, bool Expanded);
    public record BatchSetDirExpandedRequest(string WorkspacePath, List<DirExpandedEntryDto> Entries);
    public record DirExpandedEntryDto(string AbsolutePath, bool Expanded);
    public record PruneWorkspaceStateRequest(string WorkspacePath, List<string> ValidFilePaths, List<string> ValidDirPaths);
    public record CreateChatSessionRequest(
        string? WorkspacePath, string Title, string Messages,
        string? FileStates = null, string? ExpandedDirs = null,
        string? DirStructureTag = null, string? Mode = null, string? TaskId = null);
    public record UpdateChatSessionRequest(
        string Id, string Title, string Messages,
        string? FileStates = null, string? ExpandedDirs = null,
        string? DirStructureTag = null, string? Mode = null, string? TaskId = null);

    public static void MapEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/db");

        group.MapPost("/touch-workspace", (TouchWorkspaceRequest body, WorkspaceService ws) =>
        {
            ws.TouchWorkspace(body.Path);
            return Results.Ok();
        });

        group.MapGet("/workspaces", (WorkspaceService ws) =>
        {
            var workspaces = ws.GetWorkspaces();
            return Results.Ok(workspaces.Select(w => new { path = w.Path, lastOpened = w.LastOpened }));
        });

        group.MapGet("/last-workspace", (WorkspaceService ws) =>
        {
            var path = ws.GetLastWorkspace();
            return Results.Ok(new { path });
        });

        group.MapGet("/workspace-state", (string path, WorkspaceService ws) =>
        {
            var state = ws.GetWorkspaceState(path);
            return Results.Ok(new
            {
                fileStates = state.FileStates.Select(f => new { relativePath = f.RelativePath, tag = f.Tag }),
                expandedDirs = state.ExpandedDirs
            });
        });

        group.MapPost("/set-file-state", (SetFileStateRequest body, WorkspaceService ws) =>
        {
            ws.SetFileState(body.WorkspacePath, body.AbsolutePath, body.Tag);
            return Results.Ok();
        });

        group.MapPost("/remove-file-state", (RemoveFileStateRequest body, WorkspaceService ws) =>
        {
            ws.RemoveFileState(body.WorkspacePath, body.AbsolutePath);
            return Results.Ok();
        });

        group.MapPost("/batch-set-file-states", (BatchSetFileStatesRequest body, WorkspaceService ws) =>
        {
            var entries = body.States.Select(s => new FileStateEntry(s.AbsolutePath, s.Tag)).ToList();
            ws.BatchSetFileStates(body.WorkspacePath, entries);
            return Results.Ok();
        });

        group.MapPost("/batch-remove-file-states", (BatchRemoveFileStatesRequest body, WorkspaceService ws) =>
        {
            ws.BatchRemoveFileStates(body.WorkspacePath, body.AbsolutePaths);
            return Results.Ok();
        });

        group.MapPost("/clear-file-states", (ClearFileStatesRequest body, WorkspaceService ws) =>
        {
            ws.ClearFileStates(body.WorkspacePath);
            return Results.Ok();
        });

        group.MapPost("/clear-all", (ChatSessionService chatService) =>
        {
            chatService.ClearAllData();
            return Results.Ok();
        });

        group.MapPost("/set-dir-expanded", (SetDirExpandedRequest body, WorkspaceService ws) =>
        {
            ws.SetDirExpanded(body.WorkspacePath, body.AbsolutePath, body.Expanded);
            return Results.Ok();
        });

        group.MapPost("/batch-set-dir-expanded", (BatchSetDirExpandedRequest body, WorkspaceService ws) =>
        {
            var entries = body.Entries.Select(e => new DirExpandedEntry(e.AbsolutePath, e.Expanded)).ToList();
            ws.BatchSetDirExpanded(body.WorkspacePath, entries);
            return Results.Ok();
        });

        group.MapPost("/prune-workspace-state", (PruneWorkspaceStateRequest body, WorkspaceService ws) =>
        {
            ws.PruneWorkspaceState(body.WorkspacePath, body.ValidFilePaths, body.ValidDirPaths);
            return Results.Ok();
        });

        group.MapPost("/create-chat-session", (CreateChatSessionRequest body, WorkspaceService ws, ChatSessionService chatService) =>
        {
            string fileStates = body.FileStates ?? "[]";
            string expandedDirs = body.ExpandedDirs ?? "[]";

            if (body.FileStates == null && body.ExpandedDirs == null && body.WorkspacePath != null)
            {
                var state = ws.GetWorkspaceState(body.WorkspacePath);
                fileStates = JsonSerializer.Serialize(state.FileStates.Select(f => new { relativePath = f.RelativePath, tag = f.Tag }));
                expandedDirs = JsonSerializer.Serialize(state.ExpandedDirs);
            }

            string preview = ChatSessionService.ExtractPreview(body.Messages);
            string id = chatService.CreateChatSession(
                body.WorkspacePath,
                body.Title,
                body.Messages,
                fileStates,
                expandedDirs,
                body.DirStructureTag ?? "",
                body.Mode ?? "",
                body.TaskId ?? "",
                preview
            );
            return Results.Ok(new { id });
        });

        group.MapPost("/update-chat-session", (UpdateChatSessionRequest body, WorkspaceService ws, ChatSessionService chatService) =>
        {
            string fileStates = body.FileStates ?? "[]";
            string expandedDirs = body.ExpandedDirs ?? "[]";

            if (body.FileStates == null && body.ExpandedDirs == null)
            {
                var session = chatService.GetChatSession(body.Id);
                if (session?.WorkspacePath != null)
                {
                    var state = ws.GetWorkspaceState(session.WorkspacePath);
                    fileStates = JsonSerializer.Serialize(state.FileStates.Select(f => new { relativePath = f.RelativePath, tag = f.Tag }));
                    expandedDirs = JsonSerializer.Serialize(state.ExpandedDirs);
                }
            }

            string preview = ChatSessionService.ExtractPreview(body.Messages);
            chatService.UpdateChatSession(
                body.Id,
                body.Title,
                body.Messages,
                fileStates,
                expandedDirs,
                body.DirStructureTag ?? "",
                body.Mode ?? "",
                body.TaskId ?? "",
                preview
            );
            return Results.Ok();
        });

        group.MapGet("/chat-sessions", (string? workspacePath, ChatSessionService chatService) =>
        {
            var sessions = chatService.GetChatSessions(workspacePath);
            return Results.Ok(sessions);
        });

        group.MapGet("/search-chat-sessions", (string? workspacePath, string query, ChatSessionService chatService) =>
        {
            var sessions = chatService.SearchChatSessions(workspacePath, query);
            return Results.Ok(sessions);
        });

        group.MapGet("/chat-session/{id}", (string id, ChatSessionService chatService) =>
        {
            var session = chatService.GetChatSession(id);
            if (session == null) return Results.NotFound();
            return Results.Ok(session);
        });

        group.MapDelete("/chat-session/{id}", (string id, ChatSessionService chatService) =>
        {
            chatService.DeleteChatSession(id);
            return Results.Ok();
        });
    }
}