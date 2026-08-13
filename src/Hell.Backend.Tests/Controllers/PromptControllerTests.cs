using System.Net;
using System.Net.Http.Headers;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Hell.Backend.Tests.Controllers;

public class PromptControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _app.MapPromptEndpoints();
        await _app.StartAsync();
        string baseUrl = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(baseUrl) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private async Task<Workspace> SeedWorkspace(string? path = null)
    {
        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var ws = new Workspace { Path = path ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), LastOpened = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync();
        return ws;
    }

    private async Task<ChatContext> SeedContext(long workspaceId, string title = "Test Context", ChatMode mode = ChatMode.Coding)
    {
        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ctx = new ChatContext
        {
            WorkspaceId = workspaceId,
            Title = title,
            CreatedAt = now,
            UpdatedAt = now,
            Mode = mode
        };
        db.ChatContexts.Add(ctx);
        await db.SaveChangesAsync();
        return ctx;
    }

    private async Task<HttpResponseMessage> PostMsgPack<TReq>(string url, TReq body)
    {
        byte[] bytes = TestHelpers.SerializeMsgPack(body);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-msgpack");
        return await _client.PostAsync(url, content);
    }

    private async Task<T> DeserializeResponse<T>(HttpResponseMessage response)
    {
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return TestHelpers.DeserializeMsgPack<T>(bytes);
    }

    // ── GET /api/prompt/modes ────────────────────────────────────────────

    [Fact]
    public async Task GetModes_ReturnsOk()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetModes_ReturnsThreeModes()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var modes = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Equal(3, modes.Count);
    }

    [Fact]
    public async Task GetModes_ContainsCodingMode()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        var modes = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Contains(modes, m => m["Id"].ToString() == "coding" && m["Label"].ToString() == "Coding");
    }

    [Fact]
    public async Task GetModes_ContainsPlanningMode()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        var modes = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Contains(modes, m => m["Id"].ToString() == "planning" && m["Label"].ToString() == "Planning");
    }

    [Fact]
    public async Task GetModes_ContainsInitializeMode()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        var modes = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Contains(modes, m => m["Id"].ToString() == "initialize" && m["Label"].ToString() == "Initialize");
    }

    [Fact]
    public async Task GetModes_AllModesHaveIdAndLabel()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/prompt/modes");
        var modes = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.All(modes, m =>
        {
            Assert.True(m.ContainsKey("Id"));
            Assert.True(m.ContainsKey("Label"));
            Assert.False(string.IsNullOrEmpty(m["Id"].ToString()));
            Assert.False(string.IsNullOrEmpty(m["Label"].ToString()));
        });
    }

    // ── POST /api/prompt/build ───────────────────────────────────────────

    [Fact]
    public async Task Build_InvalidWorkspaceIdZero_ReturnsBadRequest()
    {
        var request = new BuildPromptRequest { WorkspaceId = 0, UserMessage = "hello" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Build_InvalidWorkspaceIdNegative_ReturnsBadRequest()
    {
        var request = new BuildPromptRequest { WorkspaceId = -1, UserMessage = "hello" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Build_NonExistentWorkspace_ReturnsNotFound()
    {
        var request = new BuildPromptRequest { WorkspaceId = 99999, UserMessage = "hello" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Build_ValidWorkspace_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "hello" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_ValidWorkspace_ReturnsPrompt()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "hello" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(result.ContainsKey("prompt"));
        Assert.False(string.IsNullOrEmpty(result["prompt"].ToString()));
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsUserMessage()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "What is C#?" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("What is C#?", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsRoleSection()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<role>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsOutputFormat()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<output_format>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsProjectMdSection()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<project_md>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsContextSection()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<context>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsUserRequestSection()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<user_request>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsClarificationProtocol()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<clarification_protocol>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsSystemReminder()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<system_reminder>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsCodingStandards()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<coding_standards>", prompt);
    }

    [Fact]
    public async Task Build_ValidWorkspace_PromptContainsCorePrinciples()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<core_principles>", prompt);
    }

    [Fact]
    public async Task Build_EmptyUserMessage_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_FirstMessage_CreatesContext()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "first message" };
        await PostMsgPack("/api/prompt/build", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        int contextCount = db.ChatContexts.Count(c => c.WorkspaceId == ws.Id);
        Assert.Equal(1, contextCount);
    }

    [Fact]
    public async Task Build_FirstMessage_SavesUserMessage()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "save me" };
        await PostMsgPack("/api/prompt/build", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext ctx = db.ChatContexts.First(c => c.WorkspaceId == ws.Id);
        int msgCount = db.Messages.Count(m => m.ContextId == ctx.Id);
        Assert.Equal(1, msgCount);
    }

    [Fact]
    public async Task Build_FirstMessage_SavedMessageHasUserRole()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "role check" };
        await PostMsgPack("/api/prompt/build", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext ctx = db.ChatContexts.First(c => c.WorkspaceId == ws.Id);
        Message msg = db.Messages.First(m => m.ContextId == ctx.Id);
        Assert.Equal(ChatRole.User, msg.Role);
    }

    [Fact]
    public async Task Build_EmptyMessage_DoesNotSaveMessage()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "" };
        await PostMsgPack("/api/prompt/build", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext? ctx = db.ChatContexts.FirstOrDefault(c => c.WorkspaceId == ws.Id);
        if (ctx != null)
        {
            int msgCount = db.Messages.Count(m => m.ContextId == ctx.Id);
            Assert.Equal(0, msgCount);
        }
    }

    [Fact]
    public async Task Build_SecondMessage_UsesExistingContext()
    {
        Workspace ws = await SeedWorkspace();
        var request1 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "first" };
        await PostMsgPack("/api/prompt/build", request1);

        var request2 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "second" };
        await PostMsgPack("/api/prompt/build", request2);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        int contextCount = db.ChatContexts.Count(c => c.WorkspaceId == ws.Id);
        Assert.Equal(1, contextCount);
    }

    [Fact]
    public async Task Build_SecondMessage_UsesDefaultTemplate()
    {
        Workspace ws = await SeedWorkspace();
        var request1 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "first" };
        await PostMsgPack("/api/prompt/build", request1);

        var request2 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "second" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request2);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("second", prompt);
        Assert.DoesNotContain("<core_principles>", prompt);
    }

    [Fact]
    public async Task Build_SecondMessage_SavesMessage()
    {
        Workspace ws = await SeedWorkspace();
        var request1 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "first" };
        await PostMsgPack("/api/prompt/build", request1);

        var request2 = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "second" };
        await PostMsgPack("/api/prompt/build", request2);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext ctx = db.ChatContexts.First(c => c.WorkspaceId == ws.Id);
        int msgCount = db.Messages.Count(m => m.ContextId == ctx.Id);
        Assert.Equal(2, msgCount);
    }

    [Fact]
    public async Task Build_SpecialCharactersInMessage_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test \"quotes\" and \\backslash" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_MultilineMessage_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "line1\nline2\nline3" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_LongMessage_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var longMessage = new string('x', 10000);
        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = longMessage };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── POST /api/prompt/build with modes ────────────────────────────────

    [Fact]
    public async Task Build_PlanningMode_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Planning Ctx", ChatMode.Planning);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "plan this" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_PlanningMode_PromptContainsPlanningRole()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Planning Ctx", ChatMode.Planning);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "plan this" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("planning", prompt.ToLower());
    }

    [Fact]
    public async Task Build_PlanningMode_PromptContainsTaskFormat()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Planning Ctx", ChatMode.Planning);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "implement feature X" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("@@TASK", prompt);
    }

    [Fact]
    public async Task Build_PlanningMode_PromptContainsPlanningStandards()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Planning Ctx", ChatMode.Planning);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "plan something" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<planning_standards>", prompt);
    }

    [Fact]
    public async Task Build_InitializeMode_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Init Ctx", ChatMode.Initialize);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "initialize" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_InitializeMode_PromptContainsProjectMdGenerationRules()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Init Ctx", ChatMode.Initialize);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "initialize project" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<hell_md_generation_rules>", prompt);
    }

    [Fact]
    public async Task Build_InitializeMode_PromptContainsProjectMdSection()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Init Ctx", ChatMode.Initialize);

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "init" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<project_md>", prompt);
    }

    // ── POST /api/prompt/build with features ─────────────────────────────

    [Fact]
    public async Task Build_WithProjectMdFeature_IncludesProjectMdContent()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.ProjectMd;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("<project_md>", prompt);
    }

    [Fact]
    public async Task Build_WithNoFeatures_ExcludesDirStructure()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.None;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.DoesNotContain("</directory_structure>", prompt);
    }

    [Fact]
    public async Task Build_AllFeatures_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.All;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_CommitHistoryFeature_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.CommitHistory;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_ChatHistoryFeature_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.ChatHistory;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Build_DirectoryStructureAndProjectMd_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ctx.Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd;
            db.ChatContexts.Update(ctx);
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── POST /api/prompt/build with file states ──────────────────────────

    [Fact]
    public async Task Build_WithInQueueFileState_IncludesFileInPrompt()
    {
        string wsPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(wsPath);
        await File.WriteAllTextAsync(Path.Combine(wsPath, "test.cs"), "public class Test {}");

        Workspace ws = await SeedWorkspace(wsPath);
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "test.cs", Tag = FileStateTag.InQueue });
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("test.cs", prompt);

        Directory.Delete(wsPath, true);
    }

    [Fact]
    public async Task Build_WithPendingFileState_IncludesFileAndTransitionsToInQueue()
    {
        string wsPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(wsPath);
        await File.WriteAllTextAsync(Path.Combine(wsPath, "pending.cs"), "class Pending {}");

        Workspace ws = await SeedWorkspace(wsPath);
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "pending.cs", Tag = FileStateTag.Pending });
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        await PostMsgPack("/api/prompt/build", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "pending.cs");
            Assert.Equal(FileStateTag.InQueue, state.Tag);
        }

        Directory.Delete(wsPath, true);
    }

    [Fact]
    public async Task Build_WithAddedFileState_NotIncludedInPrompt()
    {
        string wsPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(wsPath);
        await File.WriteAllTextAsync(Path.Combine(wsPath, "added.cs"), "class Added {}");

        Workspace ws = await SeedWorkspace(wsPath);
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "added.cs", Tag = FileStateTag.Added });
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.DoesNotContain("added.cs", prompt);

        Directory.Delete(wsPath, true);
    }

    [Fact]
    public async Task Build_MultipleFileStates_IncludesPendingAndInQueue()
    {
        string wsPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(wsPath);
        await File.WriteAllTextAsync(Path.Combine(wsPath, "file1.cs"), "class F1 {}");
        await File.WriteAllTextAsync(Path.Combine(wsPath, "file2.cs"), "class F2 {}");

        Workspace ws = await SeedWorkspace(wsPath);
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "file1.cs", Tag = FileStateTag.Pending });
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "file2.cs", Tag = FileStateTag.InQueue });
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var prompt = result["prompt"].ToString()!;
        Assert.Contains("file1.cs", prompt);
        Assert.Contains("file2.cs", prompt);

        Directory.Delete(wsPath, true);
    }

    [Fact]
    public async Task Build_FirstMessage_CopiesWorkspaceFileStatesToContext()
    {
        string wsPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(wsPath);
        await File.WriteAllTextAsync(Path.Combine(wsPath, "ws-file.cs"), "class WsFile {}");

        Workspace ws = await SeedWorkspace(wsPath);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 0, RelativePath = "ws-file.cs", Tag = FileStateTag.Pending });
            await db.SaveChangesAsync();
        }

        var request = new BuildPromptRequest { WorkspaceId = ws.Id, UserMessage = "first" };
        await PostMsgPack("/api/prompt/build", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ChatContext ctx = db.ChatContexts.First(c => c.WorkspaceId == ws.Id);
            List<ContextFileState> contextStates = [.. db.ContextFileStates.Where(f => f.ChatContextId == ctx.Id)];
            Assert.Single(contextStates);
            Assert.Equal("ws-file.cs", contextStates[0].RelativePath);
        }

        Directory.Delete(wsPath, true);
    }

    // ── POST /api/prompt/acknowledge-paste ───────────────────────────────

    [Fact]
    public async Task AcknowledgePaste_InvalidWorkspaceIdZero_ReturnsBadRequest()
    {
        var request = new AcknowledgePasteRequest { WorkspaceId = 0 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AcknowledgePaste_InvalidWorkspaceIdNegative_ReturnsBadRequest()
    {
        var request = new AcknowledgePasteRequest { WorkspaceId = -5 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AcknowledgePaste_ValidWorkspace_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new AcknowledgePasteRequest { WorkspaceId = ws.Id };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AcknowledgePaste_ValidWorkspace_ReturnsSuccess()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new AcknowledgePasteRequest { WorkspaceId = ws.Id };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToBoolean(result["success"]));
    }

    [Fact]
    public async Task AcknowledgePaste_NonExistentWorkspace_ReturnsOk()
    {
        var request = new AcknowledgePasteRequest { WorkspaceId = 99999 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AcknowledgePaste_TransitionsInQueueToAdded()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "src/test.cs", Tag = FileStateTag.InQueue });
            await db.SaveChangesAsync();
        }

        var request = new AcknowledgePasteRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/acknowledge-paste", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/test.cs");
            Assert.Equal(FileStateTag.Added, state.Tag);
        }
    }

    [Fact]
    public async Task AcknowledgePaste_PendingStateNotTransitioned()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "src/pending.cs", Tag = FileStateTag.Pending });
            await db.SaveChangesAsync();
        }

        var request = new AcknowledgePasteRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/acknowledge-paste", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/pending.cs");
            Assert.Equal(FileStateTag.Pending, state.Tag);
        }
    }

    [Fact]
    public async Task AcknowledgePaste_MultipleInQueueFiles_AllTransitioned()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "a.cs", Tag = FileStateTag.InQueue });
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "b.cs", Tag = FileStateTag.InQueue });
            await db.SaveChangesAsync();
        }

        var request = new AcknowledgePasteRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/acknowledge-paste", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            List<ContextFileState> states = [.. db.ContextFileStates.Where(f => f.ChatContextId == ctx.Id)];
            Assert.All(states, s => Assert.Equal(FileStateTag.Added, s.Tag));
        }
    }

    // ── POST /api/prompt/reset-session ───────────────────────────────────

    [Fact]
    public async Task ResetSession_InvalidWorkspaceIdZero_ReturnsBadRequest()
    {
        var request = new ResetPromptSessionRequest { WorkspaceId = 0 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ResetSession_InvalidWorkspaceIdNegative_ReturnsBadRequest()
    {
        var request = new ResetPromptSessionRequest { WorkspaceId = -1 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ResetSession_ValidWorkspace_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ResetSession_ValidWorkspace_ReturnsSuccess()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToBoolean(result["success"]));
    }

    [Fact]
    public async Task ResetSession_NonExistentWorkspace_ReturnsOk()
    {
        var request = new ResetPromptSessionRequest { WorkspaceId = 99999 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ResetSession_ResetsAddedToPending()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "src/added.cs", Tag = FileStateTag.Added });
            await db.SaveChangesAsync();
        }

        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/reset-session", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/added.cs");
            Assert.Equal(FileStateTag.Pending, state.Tag);
        }
    }

    [Fact]
    public async Task ResetSession_ResetsInQueueToPending()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "src/queued.cs", Tag = FileStateTag.InQueue });
            await db.SaveChangesAsync();
        }

        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/reset-session", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/queued.cs");
            Assert.Equal(FileStateTag.Pending, state.Tag);
        }
    }

    [Fact]
    public async Task ResetSession_PendingStateUnchanged()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "src/already-pending.cs", Tag = FileStateTag.Pending });
            await db.SaveChangesAsync();
        }

        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/reset-session", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            ContextFileState state = db.ContextFileStates.First(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/already-pending.cs");
            Assert.Equal(FileStateTag.Pending, state.Tag);
        }
    }

    [Fact]
    public async Task ResetSession_MixedStates_OnlyResetsAddedAndInQueue()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "added.cs", Tag = FileStateTag.Added });
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "queued.cs", Tag = FileStateTag.InQueue });
            db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = ctx.Id, RelativePath = "pending.cs", Tag = FileStateTag.Pending });
            await db.SaveChangesAsync();
        }

        var request = new ResetPromptSessionRequest { WorkspaceId = ws.Id };
        await PostMsgPack("/api/prompt/reset-session", request);

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            List<ContextFileState> states = [.. db.ContextFileStates.Where(f => f.ChatContextId == ctx.Id)];
            Assert.All(states, s => Assert.Equal(FileStateTag.Pending, s.Tag));
        }
    }

    // ── POST /api/prompt/set-mode ────────────────────────────────────────

    [Fact]
    public async Task SetMode_InvalidWorkspaceIdZero_ReturnsBadRequest()
    {
        var request = new PromptController.SetModeRequest(0, ChatMode.Coding);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_InvalidWorkspaceIdNegative_ReturnsBadRequest()
    {
        var request = new PromptController.SetModeRequest(-1, ChatMode.Planning);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_ValidWorkspace_CodingMode_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Coding);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_ValidWorkspace_PlanningMode_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Planning);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_ValidWorkspace_InitializeMode_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Initialize);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_ValidWorkspace_ReturnsSuccess()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id);
        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Planning);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToBoolean(result["success"]));
    }

    [Fact]
    public async Task SetMode_NonExistentWorkspace_ReturnsOk()
    {
        var request = new PromptController.SetModeRequest(99999, ChatMode.Coding);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_UpdatesContextMode()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Mode Test");

        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Planning);
        await PostMsgPack("/api/prompt/set-mode", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext updated = db.ChatContexts.First(c => c.Id == ctx.Id);
        Assert.Equal(ChatMode.Planning, updated.Mode);
    }

    [Fact]
    public async Task SetMode_SwitchFromPlanningToInitialize()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Switch Test", ChatMode.Planning);

        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Initialize);
        await PostMsgPack("/api/prompt/set-mode", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext updated = db.ChatContexts.First(c => c.Id == ctx.Id);
        Assert.Equal(ChatMode.Initialize, updated.Mode);
    }

    [Fact]
    public async Task SetMode_SwitchFromInitializeToCoding()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Switch Test", ChatMode.Initialize);

        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Coding);
        await PostMsgPack("/api/prompt/set-mode", request);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext updated = db.ChatContexts.First(c => c.Id == ctx.Id);
        Assert.Equal(ChatMode.Coding, updated.Mode);
    }

    [Fact]
    public async Task SetMode_NoContext_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        var request = new PromptController.SetModeRequest(ws.Id, ChatMode.Coding);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

// ── Error handling tests with mocked IServiceScopeFactory ─────────────────

public class PromptControllerErrorTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync(services =>
        {
            ServiceDescriptor? descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(PromptEngineService));
            if (descriptor != null) services.Remove(descriptor);

            services.AddSingleton<PromptEngineService>(sp =>
            {
                var mockScopeFactory = new Mock<IServiceScopeFactory>();
                mockScopeFactory.Setup(f => f.CreateScope()).Throws(new InvalidOperationException("Simulated scope failure"));

                var ws = sp.GetRequiredService<WorkspaceService>();
                var fs = sp.GetRequiredService<FileSystemService>();
                var logger = sp.GetRequiredService<ILogger<PromptEngineService>>();
var hub = sp.GetRequiredService<NotificationHub>();
return new PromptEngineService(fs, mockScopeFactory.Object, logger, hub);
            });
        });
        _app.MapPromptEndpoints();
        await _app.StartAsync();
        string baseUrl = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(baseUrl) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    private async Task<HttpResponseMessage> PostMsgPack<TReq>(string url, TReq body)
    {
        byte[] bytes = TestHelpers.SerializeMsgPack(body);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-msgpack");
        return await _client.PostAsync(url, content);
    }

    [Fact]
    public async Task Build_EngineThrows_Returns500()
    {
        var request = new BuildPromptRequest { WorkspaceId = 1, UserMessage = "test" };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/build", request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task AcknowledgePaste_EngineThrows_Returns500()
    {
        var request = new AcknowledgePasteRequest { WorkspaceId = 1 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/acknowledge-paste", request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task ResetSession_EngineThrows_Returns500()
    {
        var request = new ResetPromptSessionRequest { WorkspaceId = 1 };
        HttpResponseMessage response = await PostMsgPack("/api/prompt/reset-session", request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task SetMode_EngineThrows_Returns500()
    {
        var request = new PromptController.SetModeRequest(1, ChatMode.Coding);
        HttpResponseMessage response = await PostMsgPack("/api/prompt/set-mode", request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }
}