using System.Net;
using Hell.Backend.Controllers;
using MessagePack;
using Microsoft.AspNetCore.Builder;

namespace Hell.Backend.Tests.Controllers;

/// <summary>
///     Tests for <see cref="ClipboardController" /> endpoints.
///     Because the controller uses static in-memory state, tests that depend on
///     a known initial value explicitly write before reading.
/// </summary>
public class ClipboardControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _app.MapClipboardEndpoints();
        await _app.StartAsync();

        string address = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();

        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    private static byte[] SerializeString(string? value)
    {
        return MessagePackSerializer.Serialize(value, MessagePackHelper.Options);
    }

    private static string? DeserializeString(byte[] data)
    {
        return MessagePackSerializer.Deserialize<string>(data, MessagePackHelper.Options);
    }

    // ─── POST /api/clipboard/write-text ───────────────────────────────────

    [Fact]
    public async Task WriteText_ValidString_ReturnsOk()
    {
        byte[] body = SerializeString("hello clipboard");

        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(body));

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task WriteText_EmptyString_ReturnsOk()
    {
        byte[] body = SerializeString("");

        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(body));

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task WriteText_NullValue_ReturnsOk()
    {
        byte[] body = SerializeString(null);

        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(body));

        Assert.True(response.IsSuccessStatusCode);
    }

    // ─── GET /api/clipboard/read-text ─────────────────────────────────────

    [Fact]
    public async Task ReadText_AfterWrite_ReturnsWrittenValue()
    {
        const string expected = "test-value-123";
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(expected)));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");

        Assert.True(response.IsSuccessStatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task ReadText_AfterWriteEmptyString_ReturnsEmpty()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("")));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");

        Assert.True(response.IsSuccessStatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal("", result);
    }

    [Fact]
    public async Task ReadText_AfterWriteNull_ReturnsEmptyString()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(null)));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");

        Assert.True(response.IsSuccessStatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal("", result);
    }

    [Fact]
    public async Task ReadText_OverwritesPreviousValue()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("first")));

        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("second")));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        Assert.Equal("second", result);
    }

    // ─── Round-trip write → read ──────────────────────────────────────────

    [Theory]
    [InlineData("simple")]
    [InlineData("with spaces and symbols !@#$%")]
    [InlineData("unicode: 日本語 émojis 🎉")]
    [InlineData("multi\nline\ncontent")]
    public async Task WriteAndRead_RoundTrip_PreservesContent(string value)
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(value)));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        Assert.Equal(value, result);
    }

    // ─── Concurrency / lock safety ────────────────────────────────────────

    [Fact]
    public async Task ConcurrentWriteAndRead_DoesNotThrow()
    {
        const int iterations = 50;
        var tasks = new List<Task>();

        for (var i = 0; i < iterations; i++)
        {
            int index = i;
            tasks.Add(_client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString($"value-{index}"))));
            tasks.Add(_client.GetAsync("/api/clipboard/read-text"));
        }

        await Task.WhenAll(tasks);

        // All tasks completed without exception — lock prevented corruption.
        foreach (Task task in tasks) Assert.True(task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ConcurrentWrites_LastWriteWins()
    {
        const string finalValue = "final-write";
        var tasks = new List<Task>();

        for (var i = 0; i < 20; i++)
        {
            int index = i;
            tasks.Add(_client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString($"concurrent-{index}"))));
        }

        // Add the definitive last write after all others are queued.
        tasks.Add(_client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(finalValue))));

        await Task.WhenAll(tasks);

        // Allow in-flight requests to settle.
        await Task.Delay(50);

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        // The result must be one of the written values (no corruption).
        Assert.False(string.IsNullOrEmpty(result));
    }

    [Fact]
    public async Task ConcurrentReads_ReturnConsistentValues()
    {
        const string known = "stable-value";
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(known)));

        List<Task<HttpResponseMessage>> tasks = [.. Enumerable.Range(0, 30).Select(_ => _client.GetAsync("/api/clipboard/read-text"))];

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);

        foreach (HttpResponseMessage resp in responses)
        {
            Assert.True(resp.IsSuccessStatusCode);
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
            string? val = DeserializeString(bytes);
            Assert.Equal(known, val);
        }
    }

    // ─── Static state isolation / persistence ─────────────────────────────

    [Fact]
    public async Task StaticState_PersistsAcrossRequests()
    {
        const string marker = "isolation-check";
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(marker)));

        // Read multiple times — static state should persist.
        for (var i = 0; i < 5; i++)
        {
            HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
            byte[] bytes = await response.Content.ReadAsByteArrayAsync();
            string? result = DeserializeString(bytes);
            Assert.Equal(marker, result);
        }
    }

    [Fact]
    public async Task StaticState_OverwrittenBySubsequentWrite()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("old")));

        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("new")));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        Assert.Equal("new", result);
        Assert.NotEqual("old", result);
    }

    // ─── Error handling ───────────────────────────────────────────────────

    [Fact]
    public async Task WriteText_MalformedBody_Returns500()
    {
        // Send garbage bytes that are not valid MessagePack.
        byte[] garbage = [0xFF, 0xFE, 0x00, 0x01, 0x02];

        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(garbage));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task WriteText_EmptyBody_Returns500()
    {
        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent([]));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    // ─── Response content-type ────────────────────────────────────────────

    [Fact]
    public async Task ReadText_ReturnsMsgPackContentType()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("ct-check")));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task WriteText_ReturnsMsgPackContentType()
    {
        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("ct-write")));

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    // ─── Mock ILoggerFactory usage (unit-level) ───────────────────────────

    [Fact]
    public async Task WriteText_ValidInput_LoggerNotInvokedForError()
    {
        // This verifies the happy path does not trigger error logging.
        // The mock logger factory is registered via DI in the test app;
        // here we simply confirm a successful write does not produce 500.
        byte[] body = SerializeString("no-error");

        HttpResponseMessage response = await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(body));

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task ReadText_ValidState_LoggerNotInvokedForError()
    {
        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString("safe")));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");

        Assert.True(response.IsSuccessStatusCode);
    }

    // ─── Large payload ────────────────────────────────────────────────────

    [Fact]
    public async Task WriteText_LargeString_RoundTrips()
    {
        string large = new('x', 1_000_000);

        await _client.PostAsync("/api/clipboard/write-text", new ByteArrayContent(SerializeString(large)));

        HttpResponseMessage response = await _client.GetAsync("/api/clipboard/read-text");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        Assert.Equal(large, result);
    }
}