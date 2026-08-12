using System.Net;
using System.Net.Http.Headers;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Hell.Backend.Tests.Controllers;

public class ChatContextControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _app.MapChatContextEndpoints();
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

    private async Task<ChatContext> SeedContext(long workspaceId, string title = "Test Context")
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
            Mode = ChatMode.Coding
        };
        db.ChatContexts.Add(ctx);
        await db.SaveChangesAsync();
        return ctx;
    }

    private async Task<(long MessageId, long VariantId)> SeedMessage(long contextId, ChatRole role = ChatRole.User)
    {
        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var message = new Message { ContextId = contextId, ParentVariantId = null, Role = role, CreatedAt = now };
        db.Messages.Add(message);
        await db.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        db.MessageVariants.Add(variant);
        await db.SaveChangesAsync();

        var block = new ContentBlock
        {
            MessageVariantId = variant.Id,
            BlockType = ContentBlockType.Text,
            OrderIndex = 0,
            Data = "{\"text\":\"test\"}",
            SearchText = "test"
        };
        db.ContentBlocks.Add(block);
        await db.SaveChangesAsync();

        return (message.Id, variant.Id);
    }

    private async Task<HttpResponseMessage> PostMsgPack<TReq>(string url, TReq body)
    {
        byte[] bytes = TestHelpers.SerializeMsgPack(body);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-msgpack");
        return await _client.PostAsync(url, content);
    }

    private static Dictionary<string, object> AsStringDict(object obj)
    {
        if (obj is Dictionary<string, object> sd) return sd;
        var od = (Dictionary<object, object>)obj;
        return od.ToDictionary(kv => (string)kv.Key, kv => kv.Value);
    }

    private async Task<HttpResponseMessage> DeleteRequest(string url)
    {
        return await _client.DeleteAsync(url);
    }

    private async Task<T> DeserializeResponse<T>(HttpResponseMessage response)
    {
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return TestHelpers.DeserializeMsgPack<T>(bytes);
    }

    // ── POST /api/chat/context/create ──────────────────────────────────

    [Fact]
    public async Task CreateContext_ValidRequest_ReturnsId()
    {
        Workspace ws = await SeedWorkspace();

        var request = new ChatContextController.CreateContextRequest(ws.Id, "New Context");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["id"]) > 0);
    }

    [Fact]
    public async Task CreateContext_InvalidWorkspaceId_ReturnsBadRequest()
    {
        var request = new ChatContextController.CreateContextRequest(0, "Orphan");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateContext_EmptyTitle_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();

        var request = new ChatContextController.CreateContextRequest(ws.Id, "");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateContext_WhitespaceTitle_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();

        var request = new ChatContextController.CreateContextRequest(ws.Id, "   ");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateContext_NonExistentWorkspace_ReturnsBadRequest()
    {
        var request = new ChatContextController.CreateContextRequest(99999, "Orphan Context");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateContext_WithAllFields_ReturnsId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext parent = await SeedContext(ws.Id, "Parent");

        var request = new ChatContextController.CreateContextRequest(ws.Id, "Sub Task", ChatMode.Planning, "task-123", SubContextType.Task, FileStateTag.Added, "preview text", parent.Id);

        HttpResponseMessage response = await PostMsgPack("/api/chat/context/create", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["id"]) > 0);
    }

    // ── POST /api/chat/context/update ──────────────────────────────────

    [Fact]
    public async Task UpdateContext_ValidRequest_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var request = new ChatContextController.UpdateContextRequest(ctx.Id, "Updated Title", ChatMode.Planning);
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/update", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UpdateContext_InvalidId_ReturnsBadRequest()
    {
        var request = new ChatContextController.UpdateContextRequest(0, "Title");
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/update", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdateContext_WithAllFields_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var request = new ChatContextController.UpdateContextRequest(ctx.Id, "Updated", ChatMode.Initialize, "task-456", SubContextType.Task, FileStateTag.InQueue, "new preview");

        HttpResponseMessage response = await PostMsgPack("/api/chat/context/update", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── POST /api/chat/context/update-features ─────────────────────────

    [Fact]
    public async Task UpdateContextFeatures_ValidRequest_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var request = new ChatContextController.UpdateContextFeaturesRequest(ctx.Id, FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd);

        HttpResponseMessage response = await PostMsgPack("/api/chat/context/update-features", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UpdateContextFeatures_InvalidId_ReturnsBadRequest()
    {
        var request = new ChatContextController.UpdateContextFeaturesRequest(0, FeatureFlags.All);
        HttpResponseMessage response = await PostMsgPack("/api/chat/context/update-features", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── GET /api/chat/contexts ─────────────────────────────────────────

    [Fact]
    public async Task GetContexts_AllContexts_ReturnsList()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Ctx1");
        await SeedContext(ws.Id, "Ctx2");

        HttpResponseMessage response = await _client.GetAsync("/api/chat/contexts");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.True(contexts.Count >= 2);
    }

    [Fact]
    public async Task GetContexts_FilterByWorkspaceId_ReturnsFiltered()
    {
        Workspace ws1 = await SeedWorkspace();
        Workspace ws2 = await SeedWorkspace();
        await SeedContext(ws1.Id, "WS1 Context");
        await SeedContext(ws2.Id, "WS2 Context");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/contexts?workspaceId={ws1.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.All(contexts, c => Assert.Equal(ws1.Id, Convert.ToInt64(c["workspaceId"])));
    }

    [Fact]
    public async Task GetContexts_EmptyWorkspace_ReturnsEmptyList()
    {
        Workspace ws = await SeedWorkspace();

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/contexts?workspaceId={ws.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(contexts);
    }

    // ── GET /api/chat/contexts/search ──────────────────────────────────

    [Fact]
    public async Task SearchContexts_MatchingTitle_ReturnsResults()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "UniqueSearchTerm");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/contexts/search?workspaceId={ws.Id}&query=UniqueSearchTerm");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(contexts);
    }

    [Fact]
    public async Task SearchContexts_NoMatch_ReturnsEmpty()
    {
        Workspace ws = await SeedWorkspace();
        await SeedContext(ws.Id, "Something");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/contexts/search?workspaceId={ws.Id}&query=zzz_no_match_zzz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(contexts);
    }

    [Fact]
    public async Task SearchContexts_EmptyQuery_ReturnsBadRequest()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/chat/contexts/search?query=");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── GET /api/chat/context/{id} ─────────────────────────────────────

    [Fact]
    public async Task GetContextById_Existing_ReturnsFullContext()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Full Context");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(ctx.Id, Convert.ToInt64(result["id"]));
        Assert.Equal(ws.Id, Convert.ToInt64(result["workspaceId"]));
        Assert.Equal("Full Context", result["title"].ToString());
        Assert.Equal((int)ChatMode.Coding, Convert.ToInt32(result["mode"]));
    }

    [Fact]
    public async Task GetContextById_NonExistent_ReturnsNotFound()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/chat/context/99999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetContextById_IncludesMessages()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(result.ContainsKey("messages"));
    }

    // ── DELETE /api/chat/context/{id} ──────────────────────────────────

    [Fact]
    public async Task DeleteContext_Existing_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        HttpResponseMessage response = await DeleteRequest($"/api/chat/context/{ctx.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify it's gone
        HttpResponseMessage getResponse = await _client.GetAsync($"/api/chat/context/{ctx.Id}");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteContext_NonExistent_ReturnsOk()
    {
        HttpResponseMessage response = await DeleteRequest("/api/chat/context/99999");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── GET /api/chat/context/{id}/sub-tasks ───────────────────────────

    [Fact]
    public async Task GetSubTasks_WithSubTasks_ReturnsList()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext parent = await SeedContext(ws.Id, "Parent");

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var sub = new ChatContext
            {
                WorkspaceId = ws.Id,
                Title = "Sub Task",
                CreatedAt = now,
                UpdatedAt = now,
                ParentContextId = parent.Id
            };
            db.ChatContexts.Add(sub);
            await db.SaveChangesAsync();
        }

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{parent.Id}/sub-tasks");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var subTasks = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(subTasks);
        Assert.Equal("Sub Task", subTasks[0]["title"].ToString());
    }

    [Fact]
    public async Task GetSubTasks_NoSubTasks_ReturnsEmpty()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/sub-tasks");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var subTasks = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(subTasks);
    }

    // ── POST /api/chat/message/add ─────────────────────────────────────

    [Fact]
    public async Task AddMessage_ValidRequest_ReturnsMessageId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello") };
        var request = new ChatContextController.AddMessageRequest(ctx.Id, null, ChatRole.User, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["messageId"]) > 0);
    }

    [Fact]
    public async Task AddMessage_InvalidContextId_ReturnsBadRequest()
    {
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello") };
        var request = new ChatContextController.AddMessageRequest(0, null, ChatRole.User, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddMessage_NullBlocks_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var request = new ChatContextController.AddMessageRequest(ctx.Id, null, ChatRole.User, null!);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddMessage_EmptyBlocks_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var request = new ChatContextController.AddMessageRequest(ctx.Id, null, ChatRole.User, []);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddMessage_WithFiles_ReturnsMessageId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"with files\"}", "with files") };
        var files = new List<ChatContextController.MessageFileDto> { new("src/main.cs"), new("src/utils.ts") };
        var request = new ChatContextController.AddMessageRequest(ctx.Id, null, ChatRole.User, blocks, files);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["messageId"]) > 0);
    }

    [Fact]
    public async Task AddMessage_WithParentVariant_ReturnsMessageId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long parentId, long parentVariantId) = await SeedMessage(ctx.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"reply\"}", "reply") };
        var request = new ChatContextController.AddMessageRequest(ctx.Id, parentVariantId, ChatRole.Assistant, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["messageId"]) > 0);
    }

    [Fact]
    public async Task AddMessage_MultipleBlockTypes_ReturnsMessageId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"explanation\"}", "explanation"), new(ContentBlockType.FileCreate, "{\"Path\":\"new.cs\",\"Content\":\"code\"}", "new.cs"), new(ContentBlockType.ShellCommand, "{\"command\":\"dotnet build\"}", "dotnet build") };
        var request = new ChatContextController.AddMessageRequest(ctx.Id, null, ChatRole.Assistant, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── POST /api/chat/message/edit ────────────────────────────────────

    [Fact]
    public async Task EditMessage_ValidRequest_ReturnsNewVariantId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"edited content\"}", "edited content") };
        var request = new ChatContextController.EditMessageRequest(messageId, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["variantId"]) > 0);
    }

    [Fact]
    public async Task EditMessage_InvalidMessageId_ReturnsBadRequest()
    {
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"edit\"}", "edit") };
        var request = new ChatContextController.EditMessageRequest(0, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task EditMessage_NullBlocks_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var request = new ChatContextController.EditMessageRequest(messageId, null!);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task EditMessage_EmptyBlocks_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var request = new ChatContextController.EditMessageRequest(messageId, []);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task EditMessage_NonExistentMessage_ReturnsNotFound()
    {
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"edit\"}", "edit") };
        var request = new ChatContextController.EditMessageRequest(99999, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task EditMessage_CreatesNewVariantAndDeactivatesOld()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long originalVariantId) = await SeedMessage(ctx.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"new version\"}", "new version") };
        var request = new ChatContextController.EditMessageRequest(messageId, blocks);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        var newVariantId = Convert.ToInt64(result["variantId"]);
        Assert.NotEqual(originalVariantId, newVariantId);

        // Verify via get variants endpoint
        HttpResponseMessage variantsResponse = await _client.GetAsync($"/api/chat/message/{messageId}/variants");
        Assert.Equal(HttpStatusCode.OK, variantsResponse.StatusCode);

        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(variantsResponse);
        Assert.Equal(2, variants.Count);

        // New variant should be active, old should not
        Dictionary<string, object> oldVariant = variants.First(v => Convert.ToInt64(v["id"]) == originalVariantId);
        Dictionary<string, object> newVariant = variants.First(v => Convert.ToInt64(v["id"]) == newVariantId);
        Assert.False(Convert.ToBoolean(oldVariant["isActive"]));
        Assert.True(Convert.ToBoolean(newVariant["isActive"]));
    }

    [Fact]
    public async Task EditMessage_WithNewFiles_ReplacesFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"with new files\"}", "with new files") };
        var files = new List<ChatContextController.MessageFileDto> { new("new-file.cs") };
        var request = new ChatContextController.EditMessageRequest(messageId, blocks, files);

        HttpResponseMessage response = await PostMsgPack("/api/chat/message/edit", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── DELETE /api/chat/message/{id} ──────────────────────────────────

    [Fact]
    public async Task DeleteMessage_Existing_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await DeleteRequest($"/api/chat/message/{messageId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify it's gone
        HttpResponseMessage getResponse = await _client.GetAsync($"/api/chat/message/{messageId}");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteMessage_NonExistent_ReturnsOk()
    {
        HttpResponseMessage response = await DeleteRequest("/api/chat/message/99999");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DeleteMessage_CascadesToVariantsAndBlocks()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await DeleteRequest($"/api/chat/message/{messageId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify variant is gone
        HttpResponseMessage variantResponse = await _client.GetAsync($"/api/chat/variant/{variantId}");
        Assert.Equal(HttpStatusCode.NotFound, variantResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteMessage_WithDownstreamMessages_CascadesDelete()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long msg1Id, long variant1Id) = await SeedMessage(ctx.Id);

        // Add a child message
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"child\"}", "child") };
        var request = new ChatContextController.AddMessageRequest(ctx.Id, variant1Id, ChatRole.Assistant, blocks);
        HttpResponseMessage addResponse = await PostMsgPack("/api/chat/message/add", request);
        var addResult = await DeserializeResponse<Dictionary<string, object>>(addResponse);
        var childMsgId = Convert.ToInt64(addResult["messageId"]);

        // Delete parent
        HttpResponseMessage response = await DeleteRequest($"/api/chat/message/{msg1Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify child is also gone
        HttpResponseMessage childResponse = await _client.GetAsync($"/api/chat/message/{childMsgId}");
        Assert.Equal(HttpStatusCode.NotFound, childResponse.StatusCode);
    }

    // ── GET /api/chat/message/{id} ─────────────────────────────────────

    [Fact]
    public async Task GetMessage_Existing_ReturnsMessageWithVariants()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/message/{messageId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(messageId, Convert.ToInt64(result["id"]));
        Assert.Equal(ctx.Id, Convert.ToInt64(result["contextId"]));
        Assert.Equal((int)ChatRole.User, Convert.ToInt32(result["role"]));
        Assert.True(result.ContainsKey("variants"));
    }

    [Fact]
    public async Task GetMessage_NonExistent_ReturnsNotFound()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/chat/message/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ── GET /api/chat/context/{id}/active-path ─────────────────────────

    [Fact]
    public async Task GetActivePath_SingleMessage_ReturnsOneElement()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/active-path");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(path);
    }

    [Fact]
    public async Task GetActivePath_MultipleMessages_ReturnsOrderedChain()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long msg1Id, long variant1Id) = await SeedMessage(ctx.Id);

        // Add second message
        var blocks2 = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"reply\"}", "reply") };
        var req2 = new ChatContextController.AddMessageRequest(ctx.Id, variant1Id, ChatRole.Assistant, blocks2);
        HttpResponseMessage resp2 = await PostMsgPack("/api/chat/message/add", req2);
        var result2 = await DeserializeResponse<Dictionary<string, object>>(resp2);
        var msg2Id = Convert.ToInt64(result2["messageId"]);

        // Get variant of msg2 for chaining
        HttpResponseMessage variantsResp = await _client.GetAsync($"/api/chat/message/{msg2Id}/variants");
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(variantsResp);
        var variant2Id = Convert.ToInt64(variants[0]["id"]);

        // Add third message
        var blocks3 = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"follow up\"}", "follow up") };
        var req3 = new ChatContextController.AddMessageRequest(ctx.Id, variant2Id, ChatRole.User, blocks3);
        await PostMsgPack("/api/chat/message/add", req3);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/active-path");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Equal(3, path.Count);
        Assert.Equal(msg1Id, Convert.ToInt64(path[0]["id"]));
        Assert.Equal(msg2Id, Convert.ToInt64(path[1]["id"]));
        Assert.Equal((int)ChatRole.User, Convert.ToInt32(path[0]["role"]));
        Assert.Equal((int)ChatRole.Assistant, Convert.ToInt32(path[1]["role"]));
        Assert.Equal((int)ChatRole.User, Convert.ToInt32(path[2]["role"]));
    }

    [Fact]
    public async Task GetActivePath_EmptyContext_ReturnsEmptyList()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/active-path");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(path);
    }

    // ── GET /api/chat/context/{id}/all-messages ────────────────────────

    [Fact]
    public async Task GetAllMessages_WithMessages_ReturnsAll()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        await SeedMessage(ctx.Id);
        await SeedMessage(ctx.Id, ChatRole.Assistant);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/all-messages");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var messages = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public async Task GetAllMessages_EmptyContext_ReturnsEmptyList()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/all-messages");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var messages = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(messages);
    }

    [Fact]
    public async Task GetAllMessages_IncludesVariantsAndBlocks()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}/all-messages");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var messages = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(messages);

        Dictionary<string, object> msg = messages[0];
        Assert.True(msg.ContainsKey("variants"));
        var variants = ((IEnumerable<object>)msg["variants"]).ToList();
        Assert.Single(variants);
    }

    // ── POST /api/chat/variant/{id}/set-active ─────────────────────────

    [Fact]
    public async Task SetActiveVariant_ValidVariant_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long originalVariantId) = await SeedMessage(ctx.Id);

        // Create second variant
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"v2\"}", "v2") };
        var request = new ChatContextController.EditMessageRequest(messageId, blocks);
        HttpResponseMessage editResponse = await PostMsgPack("/api/chat/message/edit", request);
        var editResult = await DeserializeResponse<Dictionary<string, object>>(editResponse);
        var newVariantId = Convert.ToInt64(editResult["variantId"]);

        // Switch back to original
        HttpResponseMessage response = await PostMsgPack($"/api/chat/variant/{originalVariantId}/set-active", new Dictionary<string, object>());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify original is now active
        HttpResponseMessage variantsResponse = await _client.GetAsync($"/api/chat/message/{messageId}/variants");
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(variantsResponse);

        Dictionary<string, object> origVar = variants.First(v => Convert.ToInt64(v["id"]) == originalVariantId);
        Dictionary<string, object> newVar = variants.First(v => Convert.ToInt64(v["id"]) == newVariantId);
        Assert.True(Convert.ToBoolean(origVar["isActive"]));
        Assert.False(Convert.ToBoolean(newVar["isActive"]));
    }

    [Fact]
    public async Task SetActiveVariant_NonExistentVariant_ReturnsOk()
    {
        HttpResponseMessage response = await PostMsgPack("/api/chat/variant/99999/set-active", new Dictionary<string, object>());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── GET /api/chat/variant/{id} ─────────────────────────────────────

    [Fact]
    public async Task GetVariant_Existing_ReturnsVariantWithBlocksAndFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/variant/{variantId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(variantId, Convert.ToInt64(result["id"]));
        Assert.Equal(messageId, Convert.ToInt64(result["messageId"]));
        Assert.Equal(0, Convert.ToInt32(result["variantIndex"]));
        Assert.True(Convert.ToBoolean(result["isActive"]));
        Assert.True(result.ContainsKey("blocks"));
        Assert.True(result.ContainsKey("files"));
    }

    [Fact]
    public async Task GetVariant_NonExistent_ReturnsNotFound()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/chat/variant/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ── GET /api/chat/message/{id}/variants ────────────────────────────

    [Fact]
    public async Task GetMessageVariants_SingleVariant_ReturnsOne()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/message/{messageId}/variants");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(variants);
    }

    [Fact]
    public async Task GetMessageVariants_MultipleVariants_ReturnsOrderedByIndex()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        // Create second variant
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"v2\"}", "v2") };
        var request = new ChatContextController.EditMessageRequest(messageId, blocks);
        await PostMsgPack("/api/chat/message/edit", request);

        // Create third variant
        var blocks3 = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"v3\"}", "v3") };
        var request3 = new ChatContextController.EditMessageRequest(messageId, blocks3);
        await PostMsgPack("/api/chat/message/edit", request3);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/message/{messageId}/variants");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Equal(3, variants.Count);

        // Verify ordering by variant index
        Assert.Equal(0, Convert.ToInt32(variants[0]["variantIndex"]));
        Assert.Equal(1, Convert.ToInt32(variants[1]["variantIndex"]));
        Assert.Equal(2, Convert.ToInt32(variants[2]["variantIndex"]));

        // Only last should be active
        Assert.False(Convert.ToBoolean(variants[0]["isActive"]));
        Assert.False(Convert.ToBoolean(variants[1]["isActive"]));
        Assert.True(Convert.ToBoolean(variants[2]["isActive"]));
    }

    [Fact]
    public async Task GetMessageVariants_NonExistentMessage_ReturnsEmpty()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/chat/message/99999/variants");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Empty(variants);
    }

    // ── POST /api/chat/message/{id}/files/add ──────────────────────────

    [Fact]
    public async Task AddFilesToMessage_ValidFiles_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var files = new List<ChatContextController.MessageFileDto> { new("src/Program.cs"), new("src/Utils.cs") };
        var request = new ChatContextController.AddMessageFilesRequest(files);

        HttpResponseMessage response = await PostMsgPack($"/api/chat/message/{messageId}/files/add", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify files are attached
        HttpResponseMessage msgResponse = await _client.GetAsync($"/api/chat/message/{messageId}");
        var msg = await DeserializeResponse<Dictionary<string, object>>(msgResponse);
        var variants = ((IEnumerable<object>)msg["variants"]).ToList();
        var variant = AsStringDict(variants[0]);
        var fileList = ((IEnumerable<object>)variant["files"]).ToList();
        Assert.Equal(2, fileList.Count);
    }

    [Fact]
    public async Task AddFilesToMessage_NullFiles_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var request = new ChatContextController.AddMessageFilesRequest(null!);

        HttpResponseMessage response = await PostMsgPack($"/api/chat/message/{messageId}/files/add", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddFilesToMessage_EmptyFiles_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id);

        var request = new ChatContextController.AddMessageFilesRequest([]);

        HttpResponseMessage response = await PostMsgPack($"/api/chat/message/{messageId}/files/add", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── DELETE /api/chat/message-file/{id} ─────────────────────────────

    [Fact]
    public async Task DeleteMessageFile_Existing_ReturnsOk()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        // Add a file first
        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            var file = new MessageFile { MessageVariantId = variantId, RelativePath = "test-file.cs" };
            db.MessageFiles.Add(file);
            await db.SaveChangesAsync();
        }

        // Get the file ID
        HttpResponseMessage msgResponse = await _client.GetAsync($"/api/chat/message/{messageId}");
        var msg = await DeserializeResponse<Dictionary<string, object>>(msgResponse);
        var variants = ((IEnumerable<object>)msg["variants"]).ToList();
        var variant = AsStringDict(variants[0]);
        var fileList = ((IEnumerable<object>)variant["files"]).ToList();
        Assert.Single(fileList);
        var fileDict = AsStringDict(fileList[0]);
        var fileId = Convert.ToInt64(fileDict["id"]);

        HttpResponseMessage response = await DeleteRequest($"/api/chat/message-file/{fileId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify file is gone
        HttpResponseMessage msgResponse2 = await _client.GetAsync($"/api/chat/message/{messageId}");
        var msg2 = await DeserializeResponse<Dictionary<string, object>>(msgResponse2);
        var variants2 = ((IEnumerable<object>)msg2["variants"]).ToList();
        var variant2 = AsStringDict(variants2[0]);
        var fileList2 = ((IEnumerable<object>)variant2["files"]).ToList();
        Assert.Empty(fileList2);
    }

    [Fact]
    public async Task DeleteMessageFile_NonExistent_ReturnsOk()
    {
        HttpResponseMessage response = await DeleteRequest("/api/chat/message-file/99999");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ── Mapping verification: MapContextSummary ────────────────────────

    [Fact]
    public async Task MapContextSummary_ContainsAllExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Summary Test");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/contexts?workspaceId={ws.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(response);
        Assert.Single(contexts);

        Dictionary<string, object> summary = contexts[0];
        Assert.Equal(ctx.Id, Convert.ToInt64(summary["id"]));
        Assert.Equal(ws.Id, Convert.ToInt64(summary["workspaceId"]));
        Assert.Equal("Summary Test", summary["title"].ToString());
        Assert.True(summary.ContainsKey("createdAt"));
        Assert.True(summary.ContainsKey("updatedAt"));
        Assert.Equal((int)FileStateTag.Pending, Convert.ToInt32(summary["dirStructureTag"]));
        Assert.Equal((int)ChatMode.Coding, Convert.ToInt32(summary["mode"]));
        Assert.Equal("", summary["subContextId"].ToString());
        Assert.Equal((int)SubContextType.None, Convert.ToInt32(summary["subContextType"]));
        Assert.True(summary.ContainsKey("parentContextId"));
        Assert.Equal("", summary["messagesPreview"].ToString());
        Assert.Equal((int)FeatureFlags.None, Convert.ToInt32(summary["features"]));
    }

    // ── Mapping verification: MapContextFull ───────────────────────────

    [Fact]
    public async Task MapContextFull_ContainsAllExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id, "Full Test");

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/context/{ctx.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var full = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(ctx.Id, Convert.ToInt64(full["id"]));
        Assert.Equal(ws.Id, Convert.ToInt64(full["workspaceId"]));
        Assert.Equal("Full Test", full["title"].ToString());
        Assert.True(full.ContainsKey("createdAt"));
        Assert.True(full.ContainsKey("updatedAt"));
        Assert.True(full.ContainsKey("dirStructureTag"));
        Assert.True(full.ContainsKey("mode"));
        Assert.True(full.ContainsKey("subContextId"));
        Assert.True(full.ContainsKey("subContextType"));
        Assert.True(full.ContainsKey("parentContextId"));
        Assert.True(full.ContainsKey("messagesPreview"));
        Assert.True(full.ContainsKey("features"));
        Assert.True(full.ContainsKey("messages"));
    }

    // ── Mapping verification: MapMessage ───────────────────────────────

    [Fact]
    public async Task MapMessage_ContainsAllExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id, ChatRole.Assistant);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/message/{messageId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var msg = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(messageId, Convert.ToInt64(msg["id"]));
        Assert.Equal(ctx.Id, Convert.ToInt64(msg["contextId"]));
        Assert.True(msg.ContainsKey("parentVariantId"));
        Assert.Equal((int)ChatRole.Assistant, Convert.ToInt32(msg["role"]));
        Assert.True(msg.ContainsKey("createdAt"));
        Assert.True(msg.ContainsKey("variants"));
    }

    // ── Mapping verification: MapVariant ───────────────────────────────

    [Fact]
    public async Task MapVariant_ContainsAllExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/variant/{variantId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variant = await DeserializeResponse<Dictionary<string, object>>(response);

        Assert.Equal(variantId, Convert.ToInt64(variant["id"]));
        Assert.Equal(messageId, Convert.ToInt64(variant["messageId"]));
        Assert.Equal(0, Convert.ToInt32(variant["variantIndex"]));
        Assert.True(Convert.ToBoolean(variant["isActive"]));
        Assert.True(variant.ContainsKey("createdAt"));
        Assert.Equal((int)FeatureFlags.None, Convert.ToInt32(variant["addedFeatures"]));
        Assert.Equal((int)FeatureFlags.None, Convert.ToInt32(variant["removedFeatures"]));
        Assert.True(variant.ContainsKey("blocks"));
        Assert.True(variant.ContainsKey("files"));
    }

    [Fact]
    public async Task MapVariant_BlocksContainExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long _, long variantId) = await SeedMessage(ctx.Id);

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/variant/{variantId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variant = await DeserializeResponse<Dictionary<string, object>>(response);
                var blocks = ((IEnumerable<object>)variant["blocks"]).ToList();
        Assert.Single(blocks);
        var block = AsStringDict(blocks[0]);
        Assert.True(block.ContainsKey("id"));
        Assert.Equal((int)ContentBlockType.Text, Convert.ToInt32(block["blockType"]));
        Assert.Equal(0, Convert.ToInt32(block["orderIndex"]));
        Assert.Equal("{\"text\":\"test\"}", block["data"].ToString());
        Assert.Equal("test", block["searchText"].ToString());
        Assert.False(Convert.ToBoolean(block["isApplied"]));
        Assert.False(Convert.ToBoolean(block["isExecuted"]));
    }

    [Fact]
    public async Task MapVariant_FilesContainExpectedFields()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, long variantId) = await SeedMessage(ctx.Id);

        // Add a file
        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            var file = new MessageFile { MessageVariantId = variantId, RelativePath = "src/test.cs" };
            db.MessageFiles.Add(file);
            await db.SaveChangesAsync();
        }

        HttpResponseMessage response = await _client.GetAsync($"/api/chat/variant/{variantId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variant = await DeserializeResponse<Dictionary<string, object>>(response);
                var files = ((IEnumerable<object>)variant["files"]).ToList();
        Assert.Single(files);
        var fileDict = AsStringDict(files[0]);
        Assert.True(fileDict.ContainsKey("id"));
        Assert.Equal("src/test.cs", fileDict["relativePath"].ToString());
    }

    // ── Integration: Full conversation flow ────────────────────────────

    [Fact]
    public async Task FullConversationFlow_CreateContextAddMessagesEditAndTraverse()
    {
        // 1. Create workspace and context
        Workspace ws = await SeedWorkspace();
        var createCtxReq = new ChatContextController.CreateContextRequest(ws.Id, "Integration Test");
        HttpResponseMessage createCtxResp = await PostMsgPack("/api/chat/context/create", createCtxReq);
        Assert.Equal(HttpStatusCode.OK, createCtxResp.StatusCode);
        var ctxResult = await DeserializeResponse<Dictionary<string, object>>(createCtxResp);
        var contextId = Convert.ToInt64(ctxResult["id"]);

        // 2. Add user message
        var userBlocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"What is C#?\"}", "What is C#?") };
        var addMsgReq = new ChatContextController.AddMessageRequest(contextId, null, ChatRole.User, userBlocks);
        HttpResponseMessage addMsgResp = await PostMsgPack("/api/chat/message/add", addMsgReq);
        Assert.Equal(HttpStatusCode.OK, addMsgResp.StatusCode);
        var msgResult = await DeserializeResponse<Dictionary<string, object>>(addMsgResp);
        var userMsgId = Convert.ToInt64(msgResult["messageId"]);

        // 3. Get variant for chaining
        HttpResponseMessage variantsResp = await _client.GetAsync($"/api/chat/message/{userMsgId}/variants");
        var variants = await DeserializeResponse<List<Dictionary<string, object>>>(variantsResp);
        var userVariantId = Convert.ToInt64(variants[0]["id"]);

        // 4. Add assistant reply
        var assistantBlocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"C# is a language.\"}", "C# is a language.") };
        var replyReq = new ChatContextController.AddMessageRequest(contextId, userVariantId, ChatRole.Assistant, assistantBlocks);
        HttpResponseMessage replyResp = await PostMsgPack("/api/chat/message/add", replyReq);
        Assert.Equal(HttpStatusCode.OK, replyResp.StatusCode);

        // 5. Verify active path has 2 messages
        HttpResponseMessage pathResp = await _client.GetAsync($"/api/chat/context/{contextId}/active-path");
        var path = await DeserializeResponse<List<Dictionary<string, object>>>(pathResp);
        Assert.Equal(2, path.Count);
        Assert.Equal((int)ChatRole.User, Convert.ToInt32(path[0]["role"]));
        Assert.Equal((int)ChatRole.Assistant, Convert.ToInt32(path[1]["role"]));

        // 6. Edit user message (creates new variant)
        var editedBlocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"What is C# 12?\"}", "What is C# 12?") };
        var editReq = new ChatContextController.EditMessageRequest(userMsgId, editedBlocks);
        HttpResponseMessage editResp = await PostMsgPack("/api/chat/message/edit", editReq);
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);

        // 7. Verify message now has 2 variants
        HttpResponseMessage variantsResp2 = await _client.GetAsync($"/api/chat/message/{userMsgId}/variants");
        var variants2 = await DeserializeResponse<List<Dictionary<string, object>>>(variantsResp2);
        Assert.Equal(2, variants2.Count);

        // 8. Active path should now only have 1 message (new variant has no children)
        HttpResponseMessage pathResp2 = await _client.GetAsync($"/api/chat/context/{contextId}/active-path");
        var path2 = await DeserializeResponse<List<Dictionary<string, object>>>(pathResp2);
        Assert.Single(path2);

        // 9. Switch back to original variant
        var originalVariantId = Convert.ToInt64(variants2.First(v => Convert.ToInt32(v["variantIndex"]) == 0)["id"]);
        await PostMsgPack($"/api/chat/variant/{originalVariantId}/set-active", new Dictionary<string, object>());

        // 10. Active path should have 2 messages again
        HttpResponseMessage pathResp3 = await _client.GetAsync($"/api/chat/context/{contextId}/active-path");
        var path3 = await DeserializeResponse<List<Dictionary<string, object>>>(pathResp3);
        Assert.Equal(2, path3.Count);
    }

        // ── POST /api/chat/message/add-ai-variant ──────────────────────────
    [Fact]
    public async Task AddAiVariant_ValidRequest_ReturnsVariantId()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id, ChatRole.User);

        var rawText = "@@FILE test.txt\nhello\n@@END\n@@COMMIT add test";
        var request = new ChatContextController.AddAIVariantRequest(messageId, ws.Id, rawText);
        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add-ai-variant", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await DeserializeResponse<Dictionary<string, object>>(response);
        Assert.True(Convert.ToInt64(result["variantId"]) > 0);
    }

    [Fact]
    public async Task AddAiVariant_InvalidMessageId_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();

        var request = new ChatContextController.AddAIVariantRequest(0, ws.Id, "some text");
        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add-ai-variant", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddAiVariant_EmptyRawText_ReturnsBadRequest()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id, ChatRole.User);

        var request = new ChatContextController.AddAIVariantRequest(messageId, ws.Id, "");
        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add-ai-variant", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddAiVariant_TransitionsInQueueToAdded()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long messageId, _) = await SeedMessage(ctx.Id, ChatRole.User);

        // Seed an InQueue file state
        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState
            {
                WorkspaceId = ws.Id,
                ChatContextId = ctx.Id,
                RelativePath = "src/new-file.cs",
                Tag = FileStateTag.InQueue
            });
            await db.SaveChangesAsync();
        }

        var rawText = "@@FILE test.txt\nhello\n@@END\n@@COMMIT add test";
        var request = new ChatContextController.AddAIVariantRequest(messageId, ws.Id, rawText);
        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add-ai-variant", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify the file state transitioned to Added
        using IServiceScope verifyScope = _app.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<HellDbContext>();
        ContextFileState? state = verifyDb.ContextFileStates
            .FirstOrDefault(f => f.ChatContextId == ctx.Id && f.RelativePath == "src/new-file.cs");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task AddAiVariant_AddsFilesToLastUserVariant()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);
        (long userMsgId, long userVariantId) = await SeedMessage(ctx.Id, ChatRole.User);

        // Add an assistant message after the user message
        var blocks = new List<ChatContextController.ContentBlockDto> { new(ContentBlockType.Text, "{\"text\":\"reply\"}", "reply") };
        var addReq = new ChatContextController.AddMessageRequest(ctx.Id, userVariantId, ChatRole.Assistant, blocks);
        HttpResponseMessage addResp = await PostMsgPack("/api/chat/message/add", addReq);
        var addResult = await DeserializeResponse<Dictionary<string, object>>(addResp);
        long assistantMsgId = Convert.ToInt64(addResult["messageId"]);

        // Seed an InQueue file state
        using (IServiceScope scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            db.ContextFileStates.Add(new ContextFileState
            {
                WorkspaceId = ws.Id,
                ChatContextId = ctx.Id,
                RelativePath = "src/generated.cs",
                Tag = FileStateTag.InQueue
            });
            await db.SaveChangesAsync();
        }

        var rawText = "@@FILE test.txt\nhello\n@@END\n@@COMMIT add test";
        var request = new ChatContextController.AddAIVariantRequest(assistantMsgId, ws.Id, rawText);
        HttpResponseMessage response = await PostMsgPack("/api/chat/message/add-ai-variant", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify the file was attached to the last user message's active variant
        HttpResponseMessage msgResponse = await _client.GetAsync($"/api/chat/message/{userMsgId}");
        var msg = await DeserializeResponse<Dictionary<string, object>>(msgResponse);
        var variants = ((IEnumerable<object>)msg["variants"]).ToList();
        var variant = AsStringDict(variants[0]);
        var fileList = ((IEnumerable<object>)variant["files"]).ToList();
        Assert.Single(fileList);
        var fileDict = AsStringDict(fileList[0]);
        Assert.Equal("src/generated.cs", fileDict["relativePath"].ToString());
    }

    // ── Integration: Context pruning ───────────────────────────────────
    [Fact]
    public async Task CreateContext_ExceedingMaxPerWorkspace_PrunesOldest()
    {
        Workspace ws = await SeedWorkspace();

        // Create MaxPerWorkspace contexts
        for (var i = 0; i < ChatContext.MaxPerWorkspace; i++)
        {
            var req = new ChatContextController.CreateContextRequest(ws.Id, $"Context {i}");
            await PostMsgPack("/api/chat/context/create", req);
        }

        // Create one more to trigger pruning
        var extraReq = new ChatContextController.CreateContextRequest(ws.Id, "Extra Context");
        HttpResponseMessage extraResp = await PostMsgPack("/api/chat/context/create", extraReq);
        Assert.Equal(HttpStatusCode.OK, extraResp.StatusCode);

        // Verify count is still at max
        HttpResponseMessage listResp = await _client.GetAsync($"/api/chat/contexts?workspaceId={ws.Id}");
        var contexts = await DeserializeResponse<List<Dictionary<string, object>>>(listResp);
        Assert.Equal(ChatContext.MaxPerWorkspace, contexts.Count);
    }
}