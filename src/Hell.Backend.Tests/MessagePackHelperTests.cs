using Hell.Backend.Models;
using MessagePack;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;

namespace Hell.Backend.Tests;

public class MessagePackHelperTests
{
    #region Helpers

    private static Mock<HttpRequest> CreateMockRequest(byte[] body)
    {
        var stream = new MemoryStream(body);
        var mock = new Mock<HttpRequest>();
        mock.Setup(r => r.Body).Returns(stream);
        return mock;
    }

    private static Mock<HttpRequest> CreateMockRequest<T>(T value)
    {
        byte[] bytes = MessagePackSerializer.Serialize(value, MessagePackHelper.Options);
        return CreateMockRequest(bytes);
    }

    private static async Task<(byte[] Body, string? ContentType)> ExecuteResultAsync(IResult result)
    {
        var responseBody = new MemoryStream();

        var mockRequestHeaders = new Mock<IHeaderDictionary>();
        mockRequestHeaders.Setup(h => h[It.IsAny<string>()]).Returns(new StringValues());
        mockRequestHeaders.Setup(h => h.ContainsKey(It.IsAny<string>())).Returns(false);

        var mockRequest = new Mock<HttpRequest>();
        mockRequest.SetupGet(r => r.Headers).Returns(mockRequestHeaders.Object);

        var mockResponseHeaders = new Mock<IHeaderDictionary>();
        mockResponseHeaders.Setup(h => h[It.IsAny<string>()]).Returns(new StringValues());
        mockResponseHeaders.Setup(h => h.ContainsKey(It.IsAny<string>())).Returns(false);

        var mockResponse = new Mock<HttpResponse>();
        mockResponse.SetupGet(r => r.Body).Returns(responseBody);
        mockResponse.SetupProperty(r => r.ContentType);
        mockResponse.SetupProperty(r => r.StatusCode);
        mockResponse.SetupGet(r => r.Headers).Returns(mockResponseHeaders.Object);

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);

        var mockHttpContext = new Mock<HttpContext>();
        mockHttpContext.SetupGet(c => c.Request).Returns(mockRequest.Object);
        mockHttpContext.SetupGet(c => c.Response).Returns(mockResponse.Object);
        mockHttpContext.SetupGet(c => c.RequestServices).Returns(services.BuildServiceProvider());

        mockResponse.SetupGet(r => r.HttpContext).Returns(mockHttpContext.Object);

        await result.ExecuteAsync(mockHttpContext.Object);

        return (responseBody.ToArray(), mockResponse.Object.ContentType);
    }

    #endregion

    #region ReadAsync<T> — primitive types

    [Fact]
    public async Task ReadAsync_String_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest("hello world");
        var result = await MessagePackHelper.ReadAsync<string>(mock.Object);
        Assert.Equal("hello world", result);
    }

    [Fact]
    public async Task ReadAsync_EmptyString_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest("");
        var result = await MessagePackHelper.ReadAsync<string>(mock.Object);
        Assert.Equal("", result);
    }

    [Fact]
    public async Task ReadAsync_Int_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(42);
        var result = await MessagePackHelper.ReadAsync<int>(mock.Object);
        Assert.Equal(42, result);
    }

    [Fact]
    public async Task ReadAsync_NegativeInt_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(-999);
        var result = await MessagePackHelper.ReadAsync<int>(mock.Object);
        Assert.Equal(-999, result);
    }

    [Fact]
    public async Task ReadAsync_Long_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(long.MaxValue);
        var result = await MessagePackHelper.ReadAsync<long>(mock.Object);
        Assert.Equal(long.MaxValue, result);
    }

    [Fact]
    public async Task ReadAsync_Bool_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(true);
        var result = await MessagePackHelper.ReadAsync<bool>(mock.Object);
        Assert.True(result);
    }

    [Fact]
    public async Task ReadAsync_Double_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(3.14159);
        var result = await MessagePackHelper.ReadAsync<double>(mock.Object);
        Assert.Equal(3.14159, result);
    }

    #endregion

    #region ReadAsync<T> — complex objects

    public class SimpleDto
    {
        public string Name { get; set; } = "";
        public int Age { get; set; }
    }

    public class NestedDto
    {
        public string Id { get; set; } = "";
        public SimpleDto Inner { get; set; } = new();
        public List<string> Tags { get; set; } = [];
    }

    public record PointRecord(int X, int Y, string Label);

    public record ComplexRecord(long Id, string Title, List<string> Items, Dictionary<string, int> Scores, PointRecord? Point);

    [Fact]
    public async Task ReadAsync_ComplexObject_DeserializesCorrectly()
    {
        var dto = new SimpleDto { Name = "Alice", Age = 30 };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<SimpleDto>(mock.Object);

        Assert.Equal("Alice", result.Name);
        Assert.Equal(30, result.Age);
    }

    [Fact]
    public async Task ReadAsync_NestedObject_DeserializesCorrectly()
    {
        var dto = new NestedDto { Id = "abc-123", Inner = new SimpleDto { Name = "Bob", Age = 25 }, Tags = ["tag1", "tag2"] };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<NestedDto>(mock.Object);

        Assert.Equal("abc-123", result.Id);
        Assert.Equal("Bob", result.Inner.Name);
        Assert.Equal(25, result.Inner.Age);
        Assert.Equal(2, result.Tags.Count);
        Assert.Contains("tag1", result.Tags);
        Assert.Contains("tag2", result.Tags);
    }

    [Fact]
    public async Task ReadAsync_Record_DeserializesCorrectly()
    {
        var record = new PointRecord(10, 20, "origin");
        Mock<HttpRequest> mock = CreateMockRequest(record);

        var result = await MessagePackHelper.ReadAsync<PointRecord>(mock.Object);

        Assert.Equal(10, result.X);
        Assert.Equal(20, result.Y);
        Assert.Equal("origin", result.Label);
    }

    [Fact]
    public async Task ReadAsync_ComplexRecord_DeserializesCorrectly()
    {
        var record = new ComplexRecord(99L, "Test Record", ["a", "b", "c"], new Dictionary<string, int> { ["x"] = 1, ["y"] = 2 }, new PointRecord(5, 5, "center"));
        Mock<HttpRequest> mock = CreateMockRequest(record);

        var result = await MessagePackHelper.ReadAsync<ComplexRecord>(mock.Object);

        Assert.Equal(99L, result.Id);
        Assert.Equal("Test Record", result.Title);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(1, result.Scores["x"]);
        Assert.Equal(2, result.Scores["y"]);
        Assert.NotNull(result.Point);
        Assert.Equal(5, result.Point!.X);
    }

    #endregion

    #region ReadAsync<T> — collections

    [Fact]
    public async Task ReadAsync_ListOfString_DeserializesCorrectly()
    {
        var list = new List<string> { "one", "two", "three" };
        Mock<HttpRequest> mock = CreateMockRequest(list);

        var result = await MessagePackHelper.ReadAsync<List<string>>(mock.Object);

        Assert.Equal(3, result.Count);
        Assert.Equal("one", result[0]);
        Assert.Equal("two", result[1]);
        Assert.Equal("three", result[2]);
    }

    [Fact]
    public async Task ReadAsync_ListOfInt_DeserializesCorrectly()
    {
        var list = new List<int>
        {
            1,
            2,
            3,
            4,
            5
        };
        Mock<HttpRequest> mock = CreateMockRequest(list);

        var result = await MessagePackHelper.ReadAsync<List<int>>(mock.Object);

        Assert.Equal(5, result.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result);
    }

    [Fact]
    public async Task ReadAsync_EmptyList_DeserializesCorrectly()
    {
        var list = new List<string>();
        Mock<HttpRequest> mock = CreateMockRequest(list);

        var result = await MessagePackHelper.ReadAsync<List<string>>(mock.Object);

        Assert.Empty(result);
    }

    [Fact]
    public async Task ReadAsync_ListOfComplexObjects_DeserializesCorrectly()
    {
        var list = new List<SimpleDto> { new() { Name = "A", Age = 1 }, new() { Name = "B", Age = 2 } };
        Mock<HttpRequest> mock = CreateMockRequest(list);

        var result = await MessagePackHelper.ReadAsync<List<SimpleDto>>(mock.Object);

        Assert.Equal(2, result.Count);
        Assert.Equal("A", result[0].Name);
        Assert.Equal("B", result[1].Name);
    }

    [Fact]
    public async Task ReadAsync_Dictionary_DeserializesCorrectly()
    {
        var dict = new Dictionary<string, int> { ["alpha"] = 10, ["beta"] = 20 };
        Mock<HttpRequest> mock = CreateMockRequest(dict);

        var result = await MessagePackHelper.ReadAsync<Dictionary<string, int>>(mock.Object);

        Assert.Equal(2, result.Count);
        Assert.Equal(10, result["alpha"]);
        Assert.Equal(20, result["beta"]);
    }

    [Fact]
    public async Task ReadAsync_DictionaryOfLists_DeserializesCorrectly()
    {
        var dict = new Dictionary<string, List<int>> { ["odds"] = [1, 3, 5], ["evens"] = [2, 4, 6] };
        Mock<HttpRequest> mock = CreateMockRequest(dict);

        var result = await MessagePackHelper.ReadAsync<Dictionary<string, List<int>>>(mock.Object);

        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { 1, 3, 5 }, result["odds"]);
        Assert.Equal(new[] { 2, 4, 6 }, result["evens"]);
    }

    [Fact]
    public async Task ReadAsync_EmptyDictionary_DeserializesCorrectly()
    {
        var dict = new Dictionary<string, object>();
        Mock<HttpRequest> mock = CreateMockRequest(dict);

        var result = await MessagePackHelper.ReadAsync<Dictionary<string, object>>(mock.Object);

        Assert.Empty(result);
    }

    #endregion

    #region ReadAsync<T> — enums

    [Theory]
    [InlineData(ContentBlockType.Text)]
    [InlineData(ContentBlockType.FileDelete)]
    [InlineData(ContentBlockType.FileReplace)]
    [InlineData(ContentBlockType.FileCreate)]
    [InlineData(ContentBlockType.ShellCommand)]
    [InlineData(ContentBlockType.Commit)]
    [InlineData(ContentBlockType.FileMove)]
    [InlineData(ContentBlockType.FileCopy)]
    [InlineData(ContentBlockType.Grep)]
    [InlineData(ContentBlockType.Find)]
    [InlineData(ContentBlockType.Include)]
    [InlineData(ContentBlockType.Task)]
    [InlineData(ContentBlockType.FeatureRequest)]
    public async Task ReadAsync_ContentBlockType_DeserializesCorrectly(ContentBlockType expected)
    {
        Mock<HttpRequest> mock = CreateMockRequest(expected);
        var result = await MessagePackHelper.ReadAsync<ContentBlockType>(mock.Object);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task ReadAsync_FeatureFlags_SingleFlag_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(FeatureFlags.DirectoryStructure);
        var result = await MessagePackHelper.ReadAsync<FeatureFlags>(mock.Object);
        Assert.Equal(FeatureFlags.DirectoryStructure, result);
    }

    [Fact]
    public async Task ReadAsync_FeatureFlags_CombinedFlags_DeserializesCorrectly()
    {
        FeatureFlags flags = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd | FeatureFlags.ChatHistory;
        Mock<HttpRequest> mock = CreateMockRequest(flags);

        var result = await MessagePackHelper.ReadAsync<FeatureFlags>(mock.Object);

        Assert.Equal(flags, result);
        Assert.True(result.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(result.HasFlag(FeatureFlags.ProjectMd));
        Assert.True(result.HasFlag(FeatureFlags.ChatHistory));
        Assert.False(result.HasFlag(FeatureFlags.CommitHistory));
    }

    [Fact]
    public async Task ReadAsync_FeatureFlags_All_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(FeatureFlags.All);
        var result = await MessagePackHelper.ReadAsync<FeatureFlags>(mock.Object);
        Assert.Equal(FeatureFlags.All, result);
    }

    [Fact]
    public async Task ReadAsync_FeatureFlags_None_DeserializesCorrectly()
    {
        Mock<HttpRequest> mock = CreateMockRequest(FeatureFlags.None);
        var result = await MessagePackHelper.ReadAsync<FeatureFlags>(mock.Object);
        Assert.Equal(FeatureFlags.None, result);
    }

    [Theory]
    [InlineData(ChatRole.User)]
    [InlineData(ChatRole.Assistant)]
    public async Task ReadAsync_ChatRole_DeserializesCorrectly(ChatRole expected)
    {
        Mock<HttpRequest> mock = CreateMockRequest(expected);
        var result = await MessagePackHelper.ReadAsync<ChatRole>(mock.Object);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(ChatMode.Coding)]
    [InlineData(ChatMode.Planning)]
    [InlineData(ChatMode.Initialize)]
    public async Task ReadAsync_ChatMode_DeserializesCorrectly(ChatMode expected)
    {
        Mock<HttpRequest> mock = CreateMockRequest(expected);
        var result = await MessagePackHelper.ReadAsync<ChatMode>(mock.Object);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(FileStateTag.Pending)]
    [InlineData(FileStateTag.InQueue)]
    [InlineData(FileStateTag.Added)]
    public async Task ReadAsync_FileStateTag_DeserializesCorrectly(FileStateTag expected)
    {
        Mock<HttpRequest> mock = CreateMockRequest(expected);
        var result = await MessagePackHelper.ReadAsync<FileStateTag>(mock.Object);
        Assert.Equal(expected, result);
    }

    #endregion

    #region ReadAsync<T> — malformed data

    [Fact]
    public async Task ReadAsync_MalformedData_ThrowsMessagePackSerializationException()
    {
        byte[] garbage = [0xFF, 0xFE, 0x00, 0x01, 0x99, 0xAB];
        Mock<HttpRequest> mock = CreateMockRequest(garbage);

        await Assert.ThrowsAsync<MessagePackSerializationException>(() => MessagePackHelper.ReadAsync<SimpleDto>(mock.Object));
    }

    [Fact]
    public async Task ReadAsync_EmptyBody_ThrowsException()
    {
        Mock<HttpRequest> mock = CreateMockRequest([]);

        await Assert.ThrowsAsync<MessagePackSerializationException>(() => MessagePackHelper.ReadAsync<string>(mock.Object));
    }

    [Fact]
    public async Task ReadAsync_TruncatedData_ThrowsException()
    {
        byte[] full = MessagePackSerializer.Serialize("hello", MessagePackHelper.Options);
        byte[] truncated = full[..(full.Length / 2)];
        Mock<HttpRequest> mock = CreateMockRequest(truncated);

        await Assert.ThrowsAnyAsync<Exception>(() => MessagePackHelper.ReadAsync<string>(mock.Object));
    }

    [Fact]
    public async Task ReadAsync_WrongType_ThrowsException()
    {
        byte[] intBytes = MessagePackSerializer.Serialize(42, MessagePackHelper.Options);
        Mock<HttpRequest> mock = CreateMockRequest(intBytes);

        await Assert.ThrowsAsync<MessagePackSerializationException>(() => MessagePackHelper.ReadAsync<List<string>>(mock.Object));
    }

    #endregion

    #region Result<T> — serialization

    [Fact]
    public async Task Result_String_ReturnsCorrectBytes()
    {
        IResult result = MessagePackHelper.Result("test value");
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<string>(body, MessagePackHelper.Options);
        Assert.Equal("test value", deserialized);
    }

    [Fact]
    public async Task Result_Int_ReturnsCorrectBytes()
    {
        IResult result = MessagePackHelper.Result(12345);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<int>(body, MessagePackHelper.Options);
        Assert.Equal(12345, deserialized);
    }

    [Fact]
    public async Task Result_AnonymousObject_ReturnsCorrectBytes()
    {
        var value = new { Name = "Test", Count = 5, Active = true };
        IResult result = MessagePackHelper.Result(value);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Assert.NotEmpty(body);
        var deserialized = MessagePackSerializer.Deserialize<Dictionary<string, object>>(body, MessagePackHelper.Options);
        Assert.Equal("Test", deserialized["Name"].ToString());
    }

    [Fact]
    public async Task Result_List_ReturnsCorrectBytes()
    {
        var list = new List<string> { "a", "b", "c" };
        IResult result = MessagePackHelper.Result(list);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<List<string>>(body, MessagePackHelper.Options);
        Assert.Equal(list, deserialized);
    }

    [Fact]
    public async Task Result_NestedObject_ReturnsCorrectBytes()
    {
        var dto = new NestedDto { Id = "nested-1", Inner = new SimpleDto { Name = "Inner", Age = 10 }, Tags = ["x"] };
        IResult result = MessagePackHelper.Result(dto);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<NestedDto>(body, MessagePackHelper.Options);
        Assert.Equal("nested-1", deserialized.Id);
        Assert.Equal("Inner", deserialized.Inner.Name);
        Assert.Single(deserialized.Tags);
    }

    [Fact]
    public async Task Result_NullValue_ReturnsNilBytes()
    {
        IResult result = MessagePackHelper.Result<string?>(null);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<string?>(body, MessagePackHelper.Options);
        Assert.Null(deserialized);
    }

    [Fact]
    public async Task Result_ComplexRecord_ReturnsCorrectBytes()
    {
        var record = new ComplexRecord(1L, "Record Title", ["item1"], new Dictionary<string, int> { ["key"] = 42 }, new PointRecord(3, 4, "pt"));
        IResult result = MessagePackHelper.Result(record);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<ComplexRecord>(body, MessagePackHelper.Options);
        Assert.Equal(record.Id, deserialized.Id);
        Assert.Equal(record.Title, deserialized.Title);
        Assert.Equal(record.Items, deserialized.Items);
        Assert.Equal(record.Scores, deserialized.Scores);
        Assert.Equal(record.Point, deserialized.Point);
    }

    [Fact]
    public async Task Result_FeatureFlags_ReturnsCorrectBytes()
    {
        FeatureFlags flags = FeatureFlags.DirectoryStructure | FeatureFlags.CommitHistory;
        IResult result = MessagePackHelper.Result(flags);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<FeatureFlags>(body, MessagePackHelper.Options);
        Assert.Equal(flags, deserialized);
    }

    [Fact]
    public async Task Result_ContentBlockType_ReturnsCorrectBytes()
    {
        IResult result = MessagePackHelper.Result(ContentBlockType.FileReplace);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<ContentBlockType>(body, MessagePackHelper.Options);
        Assert.Equal(ContentBlockType.FileReplace, deserialized);
    }

    #endregion

    #region Result<T> — content type

    [Fact]
    public async Task Result_SetsMsgPackContentType()
    {
        IResult result = MessagePackHelper.Result("data");
        (_, string? contentType) = await ExecuteResultAsync(result);

        Assert.Equal("application/x-msgpack", contentType);
    }

    [Fact]
    public async Task Result_ComplexObject_SetsMsgPackContentType()
    {
        IResult result = MessagePackHelper.Result(new SimpleDto { Name = "x", Age = 1 });
        (_, string? contentType) = await ExecuteResultAsync(result);

        Assert.Equal("application/x-msgpack", contentType);
    }

    #endregion

    #region Empty()

    [Fact]
    public async Task Empty_ReturnsEmptyDictionary()
    {
        IResult result = MessagePackHelper.Empty();
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<Dictionary<string, object>>(body, MessagePackHelper.Options);
        Assert.Empty(deserialized);
    }

    [Fact]
    public async Task Empty_SetsMsgPackContentType()
    {
        IResult result = MessagePackHelper.Empty();
        (_, string? contentType) = await ExecuteResultAsync(result);

        Assert.Equal("application/x-msgpack", contentType);
    }

    [Fact]
    public async Task Empty_ReturnsNonEmptyByteArray()
    {
        IResult result = MessagePackHelper.Empty();
        (byte[] body, _) = await ExecuteResultAsync(result);

        Assert.NotEmpty(body);
    }

    #endregion

    #region Round-trip tests

    [Fact]
    public async Task RoundTrip_String_SerializeAndDeserialize()
    {
        const string original = "round trip test";
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<string>(mock.Object);

        Assert.Equal(original, deserialized);
    }

    [Fact]
    public async Task RoundTrip_Int_SerializeAndDeserialize()
    {
        const int original = 777;
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<int>(mock.Object);

        Assert.Equal(original, deserialized);
    }

    [Fact]
    public async Task RoundTrip_ComplexDto_SerializeAndDeserialize()
    {
        var original = new NestedDto { Id = "rt-001", Inner = new SimpleDto { Name = "RoundTrip", Age = 42 }, Tags = ["alpha", "beta"] };

        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<NestedDto>(mock.Object);

        Assert.Equal(original.Id, deserialized.Id);
        Assert.Equal(original.Inner.Name, deserialized.Inner.Name);
        Assert.Equal(original.Inner.Age, deserialized.Inner.Age);
        Assert.Equal(original.Tags, deserialized.Tags);
    }

    [Fact]
    public async Task RoundTrip_Record_SerializeAndDeserialize()
    {
        var original = new ComplexRecord(55L, "RoundTrip Record", ["r1", "r2"], new Dictionary<string, int> { ["score"] = 100 }, new PointRecord(7, 8, "end"));

        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<ComplexRecord>(mock.Object);

        Assert.Equal(original.Id, deserialized.Id);
        Assert.Equal(original.Title, deserialized.Title);
        Assert.Equal(original.Items, deserialized.Items);
        Assert.Equal(original.Scores, deserialized.Scores);
        Assert.Equal(original.Point, deserialized.Point);
    }

    [Fact]
    public async Task RoundTrip_ContentBlockType_SerializeAndDeserialize()
    {
        const ContentBlockType original = ContentBlockType.ShellCommand;
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<ContentBlockType>(mock.Object);

        Assert.Equal(original, deserialized);
    }

    [Fact]
    public async Task RoundTrip_FeatureFlags_SerializeAndDeserialize()
    {
        const FeatureFlags original = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd;
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<FeatureFlags>(mock.Object);

        Assert.Equal(original, deserialized);
    }

    [Fact]
    public async Task RoundTrip_List_SerializeAndDeserialize()
    {
        var original = new List<int> { 10, 20, 30 };
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<List<int>>(mock.Object);

        Assert.Equal(original, deserialized);
    }

    [Fact]
    public async Task RoundTrip_Dictionary_SerializeAndDeserialize()
    {
        var original = new Dictionary<string, string> { ["key1"] = "val1", ["key2"] = "val2" };
        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<Dictionary<string, string>>(mock.Object);

        Assert.Equal(original.Count, deserialized.Count);
        Assert.Equal(original["key1"], deserialized["key1"]);
        Assert.Equal(original["key2"], deserialized["key2"]);
    }

    #endregion

    #region Controller-shaped DTO tests

    public class WorkspaceRequestDto
    {
        public string Path { get; set; } = "";
        public long LastOpened { get; set; }
        public FeatureFlags Features { get; set; }
    }

    public class ChatContextRequestDto
    {
        public long WorkspaceId { get; set; }
        public string Title { get; set; } = "";
        public ChatMode Mode { get; set; }
        public string TaskId { get; set; } = "";
        public long? ParentContextId { get; set; }
        public FeatureFlags Features { get; set; }
    }

    public class ChatContextResponseDto
    {
        public long Id { get; set; }
        public long WorkspaceId { get; set; }
        public string Title { get; set; } = "";
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
        public ChatMode Mode { get; set; }
        public string MessagesPreview { get; set; } = "";
        public FeatureFlags Features { get; set; }
        public List<MessageDto> Messages { get; set; } = [];
    }

    public class MessageDto
    {
        public long Id { get; set; }
        public long ContextId { get; set; }
        public ChatRole Role { get; set; }
        public long CreatedAt { get; set; }
        public List<ContentBlockDto> Blocks { get; set; } = [];
    }

    public class ContentBlockDto
    {
        public long Id { get; set; }
        public ContentBlockType BlockType { get; set; }
        public int OrderIndex { get; set; }
        public string Data { get; set; } = "{}";
        public bool IsApplied { get; set; }
        public bool IsExecuted { get; set; }
    }

    public class FileActionRequestDto
    {
        public string Path { get; set; } = "";
        public string? Search { get; set; }
        public string? Replace { get; set; }
        public string? Content { get; set; }
        public ContentBlockType ActionType { get; set; }
    }

    [Fact]
    public async Task ReadAsync_WorkspaceRequestDto_DeserializesCorrectly()
    {
        var dto = new WorkspaceRequestDto { Path = "/home/user/project", LastOpened = 1700000000000, Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<WorkspaceRequestDto>(mock.Object);

        Assert.Equal("/home/user/project", result.Path);
        Assert.Equal(1700000000000, result.LastOpened);
        Assert.Equal(FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd, result.Features);
    }

    [Fact]
    public async Task ReadAsync_ChatContextRequestDto_DeserializesCorrectly()
    {
        var dto = new ChatContextRequestDto
        {
            WorkspaceId = 1,
            Title = "Fix bug #42",
            Mode = ChatMode.Coding,
            TaskId = "task-abc",
            ParentContextId = 5,
            Features = FeatureFlags.All
        };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<ChatContextRequestDto>(mock.Object);

        Assert.Equal(1, result.WorkspaceId);
        Assert.Equal("Fix bug #42", result.Title);
        Assert.Equal(ChatMode.Coding, result.Mode);
        Assert.Equal("task-abc", result.TaskId);
        Assert.Equal(5, result.ParentContextId);
        Assert.Equal(FeatureFlags.All, result.Features);
    }

    [Fact]
    public async Task ReadAsync_ChatContextRequestDto_NullParentContextId()
    {
        var dto = new ChatContextRequestDto { WorkspaceId = 2, Title = "No parent", Mode = ChatMode.Planning, ParentContextId = null };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<ChatContextRequestDto>(mock.Object);

        Assert.Null(result.ParentContextId);
    }

    [Fact]
    public async Task Result_ChatContextResponseDto_SerializesCorrectly()
    {
        var dto = new ChatContextResponseDto
        {
            Id = 10,
            WorkspaceId = 1,
            Title = "Response Context",
            CreatedAt = 1700000000000,
            UpdatedAt = 1700001000000,
            Mode = ChatMode.Coding,
            MessagesPreview = "User asked about...",
            Features = FeatureFlags.DirectoryStructure | FeatureFlags.ChatHistory,
            Messages =
            [
                new()
                {
                    Id = 100,
                    ContextId = 10,
                    Role = ChatRole.User,
                    CreatedAt = 1700000500000,
                    Blocks =
                    [
                        new()
                        {
                            Id = 1000,
                            BlockType = ContentBlockType.Text,
                            OrderIndex = 0,
                            Data = "{\"text\":\"hello\"}",
                            IsApplied = false,
                            IsExecuted = false
                        },
                        new()
                        {
                            Id = 1001,
                            BlockType = ContentBlockType.FileReplace,
                            OrderIndex = 1,
                            Data = "{\"path\":\"src/app.ts\",\"search\":\"old\",\"replace\":\"new\"}",
                            IsApplied = true,
                            IsExecuted = false
                        }
                    ]
                },
                new()
                {
                    Id = 101,
                    ContextId = 10,
                    Role = ChatRole.Assistant,
                    CreatedAt = 1700000600000,
                    Blocks = []
                }
            ]
        };

        IResult result = MessagePackHelper.Result(dto);
        (byte[] body, string? contentType) = await ExecuteResultAsync(result);

        Assert.Equal("application/x-msgpack", contentType);

        var deserialized = MessagePackSerializer.Deserialize<ChatContextResponseDto>(body, MessagePackHelper.Options);

        Assert.Equal(10, deserialized.Id);
        Assert.Equal("Response Context", deserialized.Title);
        Assert.Equal(ChatMode.Coding, deserialized.Mode);
        Assert.Equal(2, deserialized.Messages.Count);
        Assert.Equal(ChatRole.User, deserialized.Messages[0].Role);
        Assert.Equal(2, deserialized.Messages[0].Blocks.Count);
        Assert.Equal(ContentBlockType.Text, deserialized.Messages[0].Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileReplace, deserialized.Messages[0].Blocks[1].BlockType);
        Assert.True(deserialized.Messages[0].Blocks[1].IsApplied);
        Assert.Empty(deserialized.Messages[1].Blocks);
    }

    [Fact]
    public async Task ReadAsync_FileActionRequestDto_DeserializesCorrectly()
    {
        var dto = new FileActionRequestDto
        {
            Path = "src/main.cs",
            Search = "old code",
            Replace = "new code",
            Content = null,
            ActionType = ContentBlockType.FileReplace
        };
        Mock<HttpRequest> mock = CreateMockRequest(dto);

        var result = await MessagePackHelper.ReadAsync<FileActionRequestDto>(mock.Object);

        Assert.Equal("src/main.cs", result.Path);
        Assert.Equal("old code", result.Search);
        Assert.Equal("new code", result.Replace);
        Assert.Null(result.Content);
        Assert.Equal(ContentBlockType.FileReplace, result.ActionType);
    }

    [Fact]
    public async Task RoundTrip_ChatContextResponseDto_FullRoundTrip()
    {
        var original = new ChatContextResponseDto
        {
            Id = 42,
            WorkspaceId = 7,
            Title = "Full Round Trip",
            CreatedAt = 1700000000000,
            UpdatedAt = 1700002000000,
            Mode = ChatMode.Initialize,
            MessagesPreview = "Init workspace",
            Features = FeatureFlags.All,
            Messages =
            [
                new()
                {
                    Id = 200,
                    ContextId = 42,
                    Role = ChatRole.User,
                    CreatedAt = 1700000100000,
                    Blocks =
                    [
                        new()
                        {
                            Id = 2000,
                            BlockType = ContentBlockType.ShellCommand,
                            OrderIndex = 0,
                            Data = "{\"command\":\"npm install\"}",
                            IsApplied = false,
                            IsExecuted = true
                        }
                    ]
                }
            ]
        };

        IResult result = MessagePackHelper.Result(original);
        (byte[] body, _) = await ExecuteResultAsync(result);

        Mock<HttpRequest> mock = CreateMockRequest(body);
        var deserialized = await MessagePackHelper.ReadAsync<ChatContextResponseDto>(mock.Object);

        Assert.Equal(original.Id, deserialized.Id);
        Assert.Equal(original.Title, deserialized.Title);
        Assert.Equal(original.Mode, deserialized.Mode);
        Assert.Equal(original.Features, deserialized.Features);
        Assert.Single(deserialized.Messages);
        Assert.Equal(ChatRole.User, deserialized.Messages[0].Role);
        Assert.Single(deserialized.Messages[0].Blocks);
        Assert.Equal(ContentBlockType.ShellCommand, deserialized.Messages[0].Blocks[0].BlockType);
        Assert.True(deserialized.Messages[0].Blocks[0].IsExecuted);
    }

    #endregion

    #region Options property

    [Fact]
    public void Options_IsNotNull()
    {
        Assert.NotNull(MessagePackHelper.Options);
    }

    [Fact]
    public void Options_UsesContractlessResolver()
    {
        var dto = new SimpleDto { Name = "resolver test", Age = 99 };
        byte[] bytes = MessagePackSerializer.Serialize(dto, MessagePackHelper.Options);
        var deserialized = MessagePackSerializer.Deserialize<SimpleDto>(bytes, MessagePackHelper.Options);

        Assert.Equal("resolver test", deserialized.Name);
        Assert.Equal(99, deserialized.Age);
    }

    [Fact]
    public void Options_SerializesWithoutAttributes()
    {
        var record = new PointRecord(1, 2, "no-attr");
        byte[] bytes = MessagePackSerializer.Serialize(record, MessagePackHelper.Options);
        var deserialized = MessagePackSerializer.Deserialize<PointRecord>(bytes, MessagePackHelper.Options);

        Assert.Equal(record, deserialized);
    }

    #endregion

    #region Edge cases

    [Fact]
    public async Task ReadAsync_LargePayload_DeserializesCorrectly()
    {
        var largeString = new string('x', 100_000);
        Mock<HttpRequest> mock = CreateMockRequest(largeString);

        var result = await MessagePackHelper.ReadAsync<string>(mock.Object);

        Assert.Equal(100_000, result.Length);
        Assert.Equal(largeString, result);
    }

    [Fact]
    public async Task ReadAsync_UnicodeString_DeserializesCorrectly()
    {
        const string unicode = "Hello 🌍 Héllo wörld 日本語中文";
        Mock<HttpRequest> mock = CreateMockRequest(unicode);

        var result = await MessagePackHelper.ReadAsync<string>(mock.Object);

        Assert.Equal(unicode, result);
    }

    [Fact]
    public async Task Result_EmptyList_ReturnsCorrectBytes()
    {
        IResult result = MessagePackHelper.Result(new List<object>());
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<List<object>>(body, MessagePackHelper.Options);
        Assert.Empty(deserialized);
    }

    [Fact]
    public async Task Result_DeeplyNested_SerializesCorrectly()
    {
        var deep = new Dictionary<string, Dictionary<string, List<SimpleDto>>> { ["level1"] = new() { ["level2"] = [new() { Name = "deep", Age = 3 }] } };

        IResult result = MessagePackHelper.Result(deep);
        (byte[] body, _) = await ExecuteResultAsync(result);

        var deserialized = MessagePackSerializer.Deserialize<Dictionary<string, Dictionary<string, List<SimpleDto>>>>(body, MessagePackHelper.Options);

        Assert.Equal("deep", deserialized["level1"]["level2"][0].Name);
        Assert.Equal(3, deserialized["level1"]["level2"][0].Age);
    }

    [Fact]
    public async Task ReadAsync_ByteArray_DeserializesCorrectly()
    {
        byte[] original = [0x01, 0x02, 0x03, 0xFF];
        Mock<HttpRequest> mock = CreateMockRequest<byte[]>(original);

        byte[] result = await MessagePackHelper.ReadAsync<byte[]>(mock.Object);

        Assert.Equal(original, result);
    }

    #endregion
}