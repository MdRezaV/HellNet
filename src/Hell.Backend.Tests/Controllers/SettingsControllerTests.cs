using System.Net;
using Hell.Backend.Controllers;
using Hell.Backend.Services;
using MessagePack;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace Hell.Backend.Tests.Controllers;

public class SettingsControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;
    private Mock<SettingsService> _mockSettings = null!;

    public async Task InitializeAsync()
    {
        _mockSettings = new Mock<SettingsService>();

        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync(services => { services.Replace(ServiceDescriptor.Singleton(_mockSettings.Object)); });

        _app.MapSettingsEndpoints();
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

    private static byte[] SerializeString(string? value)
    {
        return MessagePackSerializer.Serialize(value, MessagePackHelper.Options);
    }

    private static string? DeserializeString(byte[] data)
    {
        return MessagePackSerializer.Deserialize<string>(data, MessagePackHelper.Options);
    }

    private async Task<HttpResponseMessage> PostSave(string? value)
    {
        byte[] body = SerializeString(value);
        return await _client.PostAsync("/api/settings/save", new ByteArrayContent(body));
    }

    // ── GET /api/settings/load ─────────────────────────────────────────

    [Fact]
    public async Task Load_SettingsExist_ReturnsJsonString()
    {
        const string json = "{\"theme\":\"dark\",\"language\":\"en\"}";
        _mockSettings.Setup(s => s.LoadSettings()).Returns(json);

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal(json, result);
    }

    [Fact]
    public async Task Load_SettingsFileNotExist_ReturnsNull()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Returns((string?)null);

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Null(result);
    }

    [Fact]
    public async Task Load_ComplexJson_ReturnsFullContent()
    {
        const string json = "{\"providers\":[{\"name\":\"openai\",\"key\":\"sk-123\"}],\"model\":\"gpt-4\"}";
        _mockSettings.Setup(s => s.LoadSettings()).Returns(json);

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal(json, result);
    }

    [Fact]
    public async Task Load_EmptyJsonObject_ReturnsEmptyBraces()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Returns("{}");

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);
        Assert.Equal("{}", result);
    }

    [Fact]
    public async Task Load_ServiceThrows_Returns500()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Throws<IOException>();

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Load_ServiceThrowsUnauthorizedAccess_Returns500()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Throws<UnauthorizedAccessException>();

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Load_ReturnsMsgPackContentType()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Returns("{\"a\":1}");

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Load_CallsServiceExactlyOnce()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Returns("{}");

        await _client.GetAsync("/api/settings/load");

        _mockSettings.Verify(s => s.LoadSettings(), Times.Once);
    }

    // ── POST /api/settings/save ────────────────────────────────────────

    [Fact]
    public async Task Save_ValidJson_ReturnsOk()
    {
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>()));

        HttpResponseMessage response = await PostSave("{\"theme\":\"light\"}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Save_ValidJson_CallsSaveSettingsWithCorrectValue()
    {
        const string json = "{\"theme\":\"dark\",\"fontSize\":14}";
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>()));

        await PostSave(json);

        _mockSettings.Verify(s => s.SaveSettings(json), Times.Once);
    }

    [Fact]
    public async Task Save_EmptyString_ReturnsBadRequest()
    {
        HttpResponseMessage response = await PostSave("");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_WhitespaceString_ReturnsBadRequest()
    {
        HttpResponseMessage response = await PostSave("   ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_TabAndNewlineWhitespace_ReturnsBadRequest()
    {
        HttpResponseMessage response = await PostSave("\t\n  \r\n");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_NullValue_ReturnsBadRequest()
    {
        HttpResponseMessage response = await PostSave(null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_ServiceThrows_Returns500()
    {
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>())).Throws<IOException>();

        HttpResponseMessage response = await PostSave("{\"valid\":true}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Save_ServiceThrowsUnauthorizedAccess_Returns500()
    {
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>())).Throws<UnauthorizedAccessException>();

        HttpResponseMessage response = await PostSave("{\"valid\":true}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Save_MalformedBody_Returns500()
    {
        byte[] garbage = [0xFF, 0xFE, 0x00, 0x01, 0x02];

        HttpResponseMessage response = await _client.PostAsync("/api/settings/save", new ByteArrayContent(garbage));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_EmptyBody_Returns500()
    {
        HttpResponseMessage response = await _client.PostAsync("/api/settings/save", new ByteArrayContent([]));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Save_ReturnsMsgPackContentType()
    {
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>()));

        HttpResponseMessage response = await PostSave("{\"a\":1}");

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Save_LargeJson_RoundTrips()
    {
        string largeJson = "{\"data\":\"" + new string('x', 100_000) + "\"}";
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>()));

        HttpResponseMessage response = await PostSave(largeJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _mockSettings.Verify(s => s.SaveSettings(largeJson), Times.Once);
    }

    // ── Round-trip: save then load ─────────────────────────────────────

    [Fact]
    public async Task SaveThenLoad_ReturnsSameContent()
    {
        const string json = "{\"theme\":\"dark\",\"language\":\"en\"}";
        string? stored = null;

        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>())).Callback<string>(v => stored = v);
        _mockSettings.Setup(s => s.LoadSettings()).Returns(() => stored);

        await PostSave(json);

        HttpResponseMessage response = await _client.GetAsync("/api/settings/load");
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        string? result = DeserializeString(bytes);

        Assert.Equal(json, result);
    }

    // ── Concurrency ────────────────────────────────────────────────────

    [Fact]
    public async Task ConcurrentSaves_DoNotThrow()
    {
        _mockSettings.Setup(s => s.SaveSettings(It.IsAny<string>()));

        List<Task<HttpResponseMessage>> tasks = [.. Enumerable.Range(0, 20).Select(i => PostSave($"{{\"index\":{i}}}"))];

        await Task.WhenAll(tasks);

        foreach (Task task in tasks) Assert.True(task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ConcurrentLoads_DoNotThrow()
    {
        _mockSettings.Setup(s => s.LoadSettings()).Returns("{}");

        List<Task<HttpResponseMessage>> tasks = [.. Enumerable.Range(0, 20).Select(_ => _client.GetAsync("/api/settings/load"))];

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);

        foreach (HttpResponseMessage resp in responses) Assert.True(resp.IsSuccessStatusCode);
    }
}