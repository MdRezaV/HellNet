using System.Data.Common;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hell.Backend.Tests.Database;

#region DbInitializer.Initialize Tests

public class DbInitializerInitializeTests : IDisposable
{
    private readonly string _tempDbPath;

    public DbInitializerInitializeTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"hell_init_test_{Guid.NewGuid()}.db");
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath)) File.Delete(_tempDbPath);
    }

    [Fact]
    public void Initialize_WithConfiguredPath_RegistersDbContextWithCorrectConnectionString()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Path"] = _tempDbPath }).Build();

        var services = new ServiceCollection();
        DbInitializer.Initialize(config, services);

        using ServiceProvider provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<HellDbContext>();

        string? connectionString = context.Database.GetConnectionString();
        Assert.Contains(_tempDbPath, connectionString);
    }

    [Fact]
    public void Initialize_WithoutConfiguredPath_UsesDefaultHellDb()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        var services = new ServiceCollection();
        DbInitializer.Initialize(config, services);

        using ServiceProvider provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<HellDbContext>();

        string? connectionString = context.Database.GetConnectionString();
        Assert.Contains("hell.db", connectionString);
    }

    [Fact]
    public void Initialize_RegistersDbContextAsScoped()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Path"] = _tempDbPath }).Build();

        var services = new ServiceCollection();
        DbInitializer.Initialize(config, services);

        ServiceDescriptor? descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(HellDbContext));
        Assert.NotNull(descriptor);
        Assert.Equal(ServiceLifetime.Scoped, descriptor!.Lifetime);
    }

    [Fact]
    public void Initialize_UsesSqliteProvider()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Path"] = _tempDbPath }).Build();

        var services = new ServiceCollection();
        DbInitializer.Initialize(config, services);

        using ServiceProvider provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<HellDbContext>();

        Assert.True(context.Database.IsSqlite());
    }
}

#endregion

#region DbInitializer.EnsureCreated Tests

public class DbInitializerEnsureCreatedTests : IDisposable
{
    private readonly string _tempDbPath;

    public DbInitializerEnsureCreatedTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"hell_ensure_test_{Guid.NewGuid()}.db");
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath)) File.Delete(_tempDbPath);
    }

    private HellDbContext CreateContextForPath(string path)
    {
        DbContextOptions<HellDbContext> options = new DbContextOptionsBuilder<HellDbContext>().UseSqlite($"Data Source={path}").Options;
        return new HellDbContext(options);
    }

    private string GetPragma(HellDbContext context, string pragma)
    {
        context.Database.OpenConnection();
        using DbCommand cmd = context.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = $"PRAGMA {pragma};";
        string result = cmd.ExecuteScalar()?.ToString() ?? "";
        context.Database.CloseConnection();
        return result;
    }

    [Fact]
    public void EnsureCreated_SetsWalJournalMode()
    {
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        string journalMode = GetPragma(context, "journal_mode");
        Assert.Equal("wal", journalMode.ToLowerInvariant());
    }

    [Fact]
    public void EnsureCreated_EnablesForeignKeys()
    {
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        string fkEnabled = GetPragma(context, "foreign_keys");
        Assert.Equal("1", fkEnabled);
    }

    [Fact]
    public void EnsureCreated_SetsBusyTimeoutTo5000()
    {
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        string busyTimeout = GetPragma(context, "busy_timeout");
        Assert.Equal("5000", busyTimeout);
    }

    [Fact]
    public void EnsureCreated_SetsCorrectSchemaVersion()
    {
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        string userVersion = GetPragma(context, "user_version");
        Assert.Equal("18", userVersion);
    }

    [Fact]
    public void EnsureCreated_CreatesAllExpectedTables()
    {
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        context.Database.OpenConnection();
        using DbCommand cmd = context.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        using DbDataReader reader = cmd.ExecuteReader();

        var tables = new List<string>();
        while (reader.Read()) tables.Add(reader.GetString(0));

        context.Database.CloseConnection();

        Assert.Contains("Workspaces", tables);
        Assert.Contains("ChatContexts", tables);
        Assert.Contains("Messages", tables);
        Assert.Contains("MessageVariants", tables);
        Assert.Contains("ContentBlocks", tables);
        Assert.Contains("MessageFiles", tables);
        Assert.Contains("ContextFileStates", tables);
        Assert.Contains("ContextFeatureStates", tables);
        Assert.Contains("ContextExpandedDirs", tables);
    }

    [Fact]
    public void EnsureCreated_WithVersionMismatch_DeletesAndRecreatesDatabase()
    {
        // Create initial database with a different schema version
        using (HellDbContext setupContext = CreateContextForPath(_tempDbPath))
        {
            setupContext.Database.EnsureCreated();
            setupContext.Database.OpenConnection();
            using DbCommand cmd = setupContext.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
            setupContext.Database.CloseConnection();
        }

        // Now call EnsureCreated which should detect mismatch and recreate
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        string userVersion = GetPragma(context, "user_version");
        Assert.Equal("18", userVersion);
    }

    [Fact]
    public void EnsureCreated_WithMatchingVersion_DoesNotDeleteDatabase()
    {
        // Create initial database with the correct schema version
        using (HellDbContext setupContext = CreateContextForPath(_tempDbPath))
        {
            setupContext.Database.EnsureCreated();
            setupContext.Database.OpenConnection();
            using DbCommand cmd = setupContext.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 18;";
            cmd.ExecuteNonQuery();

            // Insert a marker row
            cmd.CommandText = "INSERT INTO Workspaces (Path, LastOpened, Features, Mode) VALUES ('/marker', 0, 0, 0);";
            cmd.ExecuteNonQuery();
            setupContext.Database.CloseConnection();
        }

        // Call EnsureCreated — should not delete
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        // Verify marker row still exists
        Workspace? workspace = context.Workspaces.FirstOrDefault(w => w.Path == "/marker");
        Assert.NotNull(workspace);
    }

    [Fact]
    public void EnsureCreated_WithVersionMismatch_ClearsExistingData()
    {
        // Create initial database with different version and data
        using (HellDbContext setupContext = CreateContextForPath(_tempDbPath))
        {
            setupContext.Database.EnsureCreated();
            setupContext.Database.OpenConnection();
            using DbCommand cmd = setupContext.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 1;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "INSERT INTO Workspaces (Path, LastOpened, Features, Mode) VALUES ('/old-data', 0, 0, 0);";
            cmd.ExecuteNonQuery();
            setupContext.Database.CloseConnection();
        }

        // EnsureCreated should delete and recreate
        using HellDbContext context = CreateContextForPath(_tempDbPath);
        DbInitializer.EnsureCreated(context);

        Workspace? workspace = context.Workspaces.FirstOrDefault(w => w.Path == "/old-data");
        Assert.Null(workspace);
    }
}

#endregion

#region HellDbContext Model Configuration Tests

public class HellDbContextModelConfigurationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _context;

    public HellDbContextModelConfigurationTests()
    {
        (_context, _connection) = TestHelpers.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private IEntityType GetEntityType<T>() where T : class
    {
        return _context.Model.FindEntityType(typeof(T))!;
    }

    #region ContextFileState Primary Key

    [Fact]
    public void ContextFileState_HasCompositePrimaryKey()
    {
        IEntityType entityType = GetEntityType<ContextFileState>();
        IKey primaryKey = entityType.FindPrimaryKey()!;

        List<string> keyProperties = [.. primaryKey.Properties.Select(p => p.Name)];
        Assert.Contains("WorkspaceId", keyProperties);
        Assert.Contains("ChatContextId", keyProperties);
        Assert.Contains("RelativePath", keyProperties);
        Assert.Equal(3, keyProperties.Count);
    }

    #endregion

    #region ContextExpandedDir Primary Key

    [Fact]
    public void ContextExpandedDir_HasCompositePrimaryKey()
    {
        IEntityType entityType = GetEntityType<ContextExpandedDir>();
        IKey primaryKey = entityType.FindPrimaryKey()!;

        List<string> keyProperties = [.. primaryKey.Properties.Select(p => p.Name)];
        Assert.Contains("WorkspaceId", keyProperties);
        Assert.Contains("RelativePath", keyProperties);
        Assert.Equal(2, keyProperties.Count);
    }

    #endregion

    #region Workspace Indexes

    [Fact]
    public void Workspace_HasUniqueIndexOnPath()
    {
        IEntityType entityType = GetEntityType<Workspace>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["Path"]));

        Assert.NotNull(index);
        Assert.True(index!.IsUnique);
    }

    [Fact]
    public void Workspace_HasIndexOnLastOpened()
    {
        IEntityType entityType = GetEntityType<Workspace>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["LastOpened"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    #endregion

    #region ChatContext Indexes

    [Fact]
    public void ChatContext_HasIndexOnWorkspaceIdAndUpdatedAt()
    {
        IEntityType entityType = GetEntityType<ChatContext>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["WorkspaceId", "UpdatedAt"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void ChatContext_HasIndexOnUpdatedAt()
    {
        IEntityType entityType = GetEntityType<ChatContext>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["UpdatedAt"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    #endregion

    #region Message Indexes and Relationships

    [Fact]
    public void Message_HasIndexOnContextIdAndParentVariantId()
    {
        IEntityType entityType = GetEntityType<Message>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["ContextId", "ParentVariantId"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void Message_ParentVariantRelationship_UsesRestrictDelete()
    {
        IEntityType entityType = GetEntityType<Message>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(MessageVariant));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Restrict, fk!.DeleteBehavior);
    }

    #endregion

    #region MessageVariant Indexes and Relationships

    [Fact]
    public void MessageVariant_HasIndexOnMessageIdAndVariantIndex()
    {
        IEntityType entityType = GetEntityType<MessageVariant>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["MessageId", "VariantIndex"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void MessageVariant_HasIndexOnMessageIdAndIsActive()
    {
        IEntityType entityType = GetEntityType<MessageVariant>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["MessageId", "IsActive"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    #endregion

    #region ContentBlock Indexes and Defaults

    [Fact]
    public void ContentBlock_HasIndexOnMessageVariantIdAndOrderIndex()
    {
        IEntityType entityType = GetEntityType<ContentBlock>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["MessageVariantId", "OrderIndex"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void ContentBlock_HasIndexOnBlockType()
    {
        IEntityType entityType = GetEntityType<ContentBlock>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["BlockType"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void ContentBlock_IsApplied_HasDefaultValueFalse()
    {
        IEntityType entityType = GetEntityType<ContentBlock>();
        IProperty property = entityType.FindProperty(nameof(ContentBlock.IsApplied))!;

        Assert.Equal(false, property.GetDefaultValue());
    }

    [Fact]
    public void ContentBlock_IsExecuted_HasDefaultValueFalse()
    {
        IEntityType entityType = GetEntityType<ContentBlock>();
        IProperty property = entityType.FindProperty(nameof(ContentBlock.IsExecuted))!;

        Assert.Equal(false, property.GetDefaultValue());
    }

    #endregion

    #region MessageFile Indexes

    [Fact]
    public void MessageFile_HasIndexOnMessageVariantId()
    {
        IEntityType entityType = GetEntityType<MessageFile>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["MessageVariantId"]));

        Assert.NotNull(index);
        Assert.False(index!.IsUnique);
    }

    [Fact]
    public void MessageFile_HasUniqueIndexOnMessageVariantIdAndRelativePath()
    {
        IEntityType entityType = GetEntityType<MessageFile>();
        IIndex? index = entityType.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["MessageVariantId", "RelativePath"]));

        Assert.NotNull(index);
        Assert.True(index!.IsUnique);
    }

    #endregion

    #region Workspace Relationships (DeleteBehavior)

    [Fact]
    public void Workspace_FileStates_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<ContextFileState>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(Workspace));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    [Fact]
    public void Workspace_ExpandedDirs_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<ContextExpandedDir>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(Workspace));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    [Fact]
    public void Workspace_Contexts_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<ChatContext>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(Workspace) && f.Properties.Select(p => p.Name).Contains("WorkspaceId"));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    #endregion

    #region ChatContext Relationships

    [Fact]
    public void ChatContext_Messages_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<Message>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(ChatContext));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    [Fact]
    public void ChatContext_ParentContext_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<ChatContext>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(ChatContext) && f.Properties.Select(p => p.Name).Contains("ParentContextId"));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    #endregion

    #region MessageVariant Relationships

    [Fact]
    public void MessageVariant_ContentBlocks_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<ContentBlock>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(MessageVariant));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    [Fact]
    public void MessageVariant_Files_UsesCascadeDelete()
    {
        IEntityType entityType = GetEntityType<MessageFile>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(MessageVariant));

        Assert.NotNull(fk);
        Assert.Equal(DeleteBehavior.Cascade, fk!.DeleteBehavior);
    }

    [Fact]
    public void MessageVariant_Children_UsesRestrictDelete()
    {
        IEntityType entityType = GetEntityType<MessageVariant>();
        IForeignKey? fk = entityType.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(MessageVariant) && f.Properties.Select(p => p.Name).Contains("ParentVariantId"));

        // MessageVariant.Children -> Message.ParentVariant uses Restrict
        // This is actually on the Message entity side
        IEntityType messageEntity = GetEntityType<Message>();
        IForeignKey? messageFk = messageEntity.GetForeignKeys().FirstOrDefault(f => f.PrincipalEntityType.ClrType == typeof(MessageVariant));

        Assert.NotNull(messageFk);
        Assert.Equal(DeleteBehavior.Restrict, messageFk!.DeleteBehavior);
    }

    #endregion
}

#endregion

#region HellDbContext Cascade Delete End-to-End Tests

public class HellDbContextCascadeDeleteTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _context;

    public HellDbContextCascadeDeleteTests()
    {
        (_context, _connection) = TestHelpers.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task DeleteWorkspace_CascadesToFileStates()
    {
        var workspace = new Workspace { Path = "/cascade-test", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var fileState = new ContextFileState { WorkspaceId = workspace.Id, ChatContextId = 0, RelativePath = "test.txt", Tag = FileStateTag.Pending };
        _context.ContextFileStates.Add(fileState);
        await _context.SaveChangesAsync();

        _context.Workspaces.Remove(workspace);
        await _context.SaveChangesAsync();

        ContextFileState? remaining = await _context.ContextFileStates.FirstOrDefaultAsync(f => f.WorkspaceId == workspace.Id && f.RelativePath == "test.txt");
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteWorkspace_CascadesToExpandedDirs()
    {
        var workspace = new Workspace { Path = "/cascade-dirs", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var expandedDir = new ContextExpandedDir { WorkspaceId = workspace.Id, RelativePath = "src/components" };
        _context.ContextExpandedDirs.Add(expandedDir);
        await _context.SaveChangesAsync();

        _context.Workspaces.Remove(workspace);
        await _context.SaveChangesAsync();

        ContextExpandedDir? remaining = await _context.ContextExpandedDirs.FirstOrDefaultAsync(d => d.WorkspaceId == workspace.Id && d.RelativePath == "src/components");
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteWorkspace_CascadesToChatContexts()
    {
        var workspace = new Workspace { Path = "/cascade-contexts", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Test Context",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        _context.Workspaces.Remove(workspace);
        await _context.SaveChangesAsync();

        ChatContext? remaining = await _context.ChatContexts.FirstOrDefaultAsync(c => c.WorkspaceId == workspace.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteChatContext_CascadesToMessages()
    {
        var workspace = new Workspace { Path = "/cascade-msg", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Msg Context",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        _context.ChatContexts.Remove(chatContext);
        await _context.SaveChangesAsync();

        Message? remaining = await _context.Messages.FirstOrDefaultAsync(m => m.ContextId == chatContext.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteMessage_CascadesToVariants()
    {
        var workspace = new Workspace { Path = "/cascade-var", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Variant Context",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        _context.Messages.Remove(message);
        await _context.SaveChangesAsync();

        MessageVariant? remaining = await _context.MessageVariants.FirstOrDefaultAsync(v => v.MessageId == message.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteMessageVariant_CascadesToContentBlocks()
    {
        var workspace = new Workspace { Path = "/cascade-blocks", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Block Context",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        var block = new ContentBlock
        {
            MessageVariantId = variant.Id,
            BlockType = ContentBlockType.Text,
            OrderIndex = 0,
            Data = "{\"text\":\"test\"}",
            SearchText = "test"
        };
        _context.ContentBlocks.Add(block);
        await _context.SaveChangesAsync();

        _context.MessageVariants.Remove(variant);
        await _context.SaveChangesAsync();

        ContentBlock? remaining = await _context.ContentBlocks.FirstOrDefaultAsync(b => b.MessageVariantId == variant.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteMessageVariant_CascadesToMessageFiles()
    {
        var workspace = new Workspace { Path = "/cascade-files", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "File Context",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        var file = new MessageFile { MessageVariantId = variant.Id, RelativePath = "src/app.ts" };
        _context.MessageFiles.Add(file);
        await _context.SaveChangesAsync();

        _context.MessageVariants.Remove(variant);
        await _context.SaveChangesAsync();

        MessageFile? remaining = await _context.MessageFiles.FirstOrDefaultAsync(f => f.MessageVariantId == variant.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteChatContext_CascadesToSubTasks()
    {
        var workspace = new Workspace { Path = "/cascade-subtasks", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var parentContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Parent",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(parentContext);
        await _context.SaveChangesAsync();

        var childContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Child",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Planning,
            ParentContextId = parentContext.Id
        };
        _context.ChatContexts.Add(childContext);
        await _context.SaveChangesAsync();

        _context.ChatContexts.Remove(parentContext);
        await _context.SaveChangesAsync();

        ChatContext? remaining = await _context.ChatContexts.FirstOrDefaultAsync(c => c.ParentContextId == parentContext.Id);
        Assert.Null(remaining);
    }

    [Fact]
    public async Task DeleteWorkspace_CascadesEntireTree()
    {
        var workspace = new Workspace { Path = "/cascade-full", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Full Tree",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        var block = new ContentBlock
        {
            MessageVariantId = variant.Id,
            BlockType = ContentBlockType.Text,
            OrderIndex = 0,
            Data = "{\"text\":\"full tree\"}",
            SearchText = "full tree"
        };
        _context.ContentBlocks.Add(block);

        var file = new MessageFile { MessageVariantId = variant.Id, RelativePath = "full/tree.ts" };
        _context.MessageFiles.Add(file);
        await _context.SaveChangesAsync();

        _context.Workspaces.Remove(workspace);
        await _context.SaveChangesAsync();

        Assert.Empty(await _context.ChatContexts.Where(c => c.WorkspaceId == workspace.Id).ToListAsync());
        Assert.Empty(await _context.Messages.Where(m => m.ContextId == chatContext.Id).ToListAsync());
        Assert.Empty(await _context.MessageVariants.Where(v => v.MessageId == message.Id).ToListAsync());
        Assert.Empty(await _context.ContentBlocks.Where(b => b.MessageVariantId == variant.Id).ToListAsync());
        Assert.Empty(await _context.MessageFiles.Where(f => f.MessageVariantId == variant.Id).ToListAsync());
    }

    [Fact]
    public async Task DeleteVariantWithChildren_ThrowsDueToRestrict()
    {
        var workspace = new Workspace { Path = "/restrict-test", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Restrict",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var firstMessage = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(firstMessage);
        await _context.SaveChangesAsync();

        var firstVariant = new MessageVariant { MessageId = firstMessage.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(firstVariant);
        await _context.SaveChangesAsync();

        // Second message references the first variant as parent
        var secondMessage = new Message { ContextId = chatContext.Id, ParentVariantId = firstVariant.Id, Role = ChatRole.Assistant, CreatedAt = 2 };
        _context.Messages.Add(secondMessage);
        await _context.SaveChangesAsync();

                // Detach the dependent so the FK constraint is enforced at the database level
        _context.Entry(secondMessage).State = EntityState.Detached;
        _context.MessageVariants.Remove(firstVariant);
        await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
    }
}

#endregion

#region HellDbContext Default Values Tests

public class HellDbContextDefaultValuesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _context;

    public HellDbContextDefaultValuesTests()
    {
        (_context, _connection) = TestHelpers.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task ContentBlock_IsApplied_DefaultsToFalse()
    {
        var workspace = new Workspace { Path = "/defaults", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Defaults",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        var block = new ContentBlock
        {
            MessageVariantId = variant.Id,
            BlockType = ContentBlockType.Text,
            OrderIndex = 0,
            Data = "{}",
            SearchText = ""
        };
        _context.ContentBlocks.Add(block);
        await _context.SaveChangesAsync();

        ContentBlock? loaded = await _context.ContentBlocks.FindAsync(block.Id);
        Assert.NotNull(loaded);
        Assert.False(loaded!.IsApplied);
        Assert.False(loaded.IsExecuted);
    }

    [Fact]
    public async Task Workspace_Features_DefaultsToNone()
    {
        var workspace = new Workspace { Path = "/feat-default", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        Workspace? loaded = await _context.Workspaces.FindAsync(workspace.Id);
        Assert.NotNull(loaded);
        Assert.Equal(FeatureFlags.None, loaded!.Features);
    }

    [Fact]
    public async Task ChatContext_Features_DefaultsToNone()
    {
        var workspace = new Workspace { Path = "/ctx-feat", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Features",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        ChatContext? loaded = await _context.ChatContexts.FindAsync(chatContext.Id);
        Assert.NotNull(loaded);
        Assert.Equal(FeatureFlags.None, loaded!.Features);
    }
}

#endregion

#region HellDbContext Unique Constraint Tests

public class HellDbContextUniqueConstraintTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _context;

    public HellDbContextUniqueConstraintTests()
    {
        (_context, _connection) = TestHelpers.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Workspace_DuplicatePath_ThrowsDbUpdateException()
    {
        var ws1 = new Workspace { Path = "/unique-path", LastOpened = 1 };
        var ws2 = new Workspace { Path = "/unique-path", LastOpened = 2 };

        _context.Workspaces.Add(ws1);
        await _context.SaveChangesAsync();

        _context.Workspaces.Add(ws2);
        await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
    }

    [Fact]
    public async Task MessageFile_DuplicateVariantAndPath_ThrowsDbUpdateException()
    {
        var workspace = new Workspace { Path = "/dup-file", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Dup",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant);
        await _context.SaveChangesAsync();

        var file1 = new MessageFile { MessageVariantId = variant.Id, RelativePath = "same/file.ts" };
        _context.MessageFiles.Add(file1);
        await _context.SaveChangesAsync();

        var file2 = new MessageFile { MessageVariantId = variant.Id, RelativePath = "same/file.ts" };
        _context.MessageFiles.Add(file2);
        await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
    }

    [Fact]
    public async Task MessageFile_SamePathDifferentVariants_Succeeds()
    {
        var workspace = new Workspace { Path = "/diff-variant", LastOpened = 1 };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "DiffVariant",
            CreatedAt = 1,
            UpdatedAt = 1,
            Mode = ChatMode.Coding
        };
        _context.ChatContexts.Add(chatContext);
        await _context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, Role = ChatRole.User, CreatedAt = 1 };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        var variant1 = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = 1 };
        _context.MessageVariants.Add(variant1);

        var variant2 = new MessageVariant { MessageId = message.Id, VariantIndex = 1, IsActive = false, CreatedAt = 2 };
        _context.MessageVariants.Add(variant2);
        await _context.SaveChangesAsync();

        var file1 = new MessageFile { MessageVariantId = variant1.Id, RelativePath = "shared/file.ts" };
        var file2 = new MessageFile { MessageVariantId = variant2.Id, RelativePath = "shared/file.ts" };

        _context.MessageFiles.Add(file1);
        _context.MessageFiles.Add(file2);

        Exception? exception = await Record.ExceptionAsync(() => _context.SaveChangesAsync());
        Assert.Null(exception);
    }
}

#endregion