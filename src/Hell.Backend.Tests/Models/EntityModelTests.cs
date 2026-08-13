using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Tests.Models;

#region ChatContext Tests

public class ChatContextTests
{
    [Fact]
    public void MaxPerWorkspace_Is100()
    {
        Assert.Equal(100, ChatContext.MaxPerWorkspace);
    }

    [Fact]
    public void Default_Title_IsEmptyString()
    {
        var ctx = new ChatContext();
        Assert.Equal("", ctx.Title);
    }

    [Fact]
    public void Default_SubContextId_IsEmptyString()
    {
        var ctx = new ChatContext();
        Assert.Equal("", ctx.SubContextId);
    }

    [Fact]
    public void Default_SubContextType_IsNone()
    {
        var ctx = new ChatContext();
        Assert.Equal(SubContextType.None, ctx.SubContextType);
    }

    [Fact]
    public void Default_MessagesPreview_IsEmptyString()
    {
        var ctx = new ChatContext();
        Assert.Equal("", ctx.MessagesPreview);
    }

    [Fact]
    public void Default_Features_IsNone()
    {
        var ctx = new ChatContext();
        Assert.Equal(FeatureFlags.None, ctx.Features);
    }

    [Fact]
    public void Default_ParentContextId_IsNull()
    {
        var ctx = new ChatContext();
        Assert.Null(ctx.ParentContextId);
    }

    [Fact]
    public void Default_ParentContext_IsNull()
    {
        var ctx = new ChatContext();
        Assert.Null(ctx.ParentContext);
    }

    [Fact]
    public void Default_CreatedAt_IsZero()
    {
        var ctx = new ChatContext();
        Assert.Equal(0, ctx.CreatedAt);
    }

    [Fact]
    public void Default_UpdatedAt_IsZero()
    {
        var ctx = new ChatContext();
        Assert.Equal(0, ctx.UpdatedAt);
    }

    [Fact]
    public void Default_DirStructureTag_IsPending()
    {
        var ctx = new ChatContext();
        Assert.Equal(FileStateTag.Pending, ctx.DirStructureTag);
    }

    [Fact]
    public void Default_Mode_IsCoding()
    {
        var ctx = new ChatContext();
        Assert.Equal(ChatMode.Coding, ctx.Mode);
    }

    [Fact]
    public void Navigation_SubTasks_Initialized()
    {
        var ctx = new ChatContext();
        Assert.NotNull(ctx.SubTasks);
        Assert.Empty(ctx.SubTasks);
    }

    [Fact]
    public void Navigation_UserMessages_Initialized()
    {
        var ctx = new ChatContext();
        Assert.NotNull(ctx.UserMessages);
        Assert.Empty(ctx.UserMessages);
    }

    [Fact]
    public void Navigation_AssistantMessages_Initialized()
    {
        var ctx = new ChatContext();
        Assert.NotNull(ctx.AssistantMessages);
        Assert.Empty(ctx.AssistantMessages);
    }

    [Fact]
    public void WorkspaceId_CanBeSet()
    {
        var ctx = new ChatContext { WorkspaceId = 42 };
        Assert.Equal(42, ctx.WorkspaceId);
    }

    [Fact]
    public void Title_CanBeSet()
    {
        var ctx = new ChatContext { Title = "Test Title" };
        Assert.Equal("Test Title", ctx.Title);
    }

    [Fact]
    public void Mode_CanBeSetToPlanning()
    {
        var ctx = new ChatContext { Mode = ChatMode.Planning };
        Assert.Equal(ChatMode.Planning, ctx.Mode);
    }

    [Fact]
    public void Mode_CanBeSetToInitialize()
    {
        var ctx = new ChatContext { Mode = ChatMode.Initialize };
        Assert.Equal(ChatMode.Initialize, ctx.Mode);
    }

    [Fact]
    public void SubContextId_CanBeSet()
    {
        var ctx = new ChatContext { SubContextId = "task-123" };
        Assert.Equal("task-123", ctx.SubContextId);
    }

    [Fact]
    public void SubContextType_CanBeSetToReview()
    {
        var ctx = new ChatContext { SubContextType = SubContextType.Review };
        Assert.Equal(SubContextType.Review, ctx.SubContextType);
    }

    [Fact]
    public void Features_CanBeCombined()
    {
        var ctx = new ChatContext { Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd };
        Assert.True(ctx.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(ctx.Features.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(ctx.Features.HasFlag(FeatureFlags.CommitHistory));
    }
}

#endregion

#region ContentBlock Tests

public class ContentBlockTests
{
    [Fact]
    public void Default_IsApplied_IsFalse()
    {
        var block = new ContentBlock();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Default_IsExecuted_IsFalse()
    {
        var block = new ContentBlock();
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Default_Data_IsEmptyJsonObject()
    {
        var block = new ContentBlock();
        Assert.Equal("{}", block.Data);
    }

    [Fact]
    public void Default_SearchText_IsEmptyString()
    {
        var block = new ContentBlock();
        Assert.Equal("", block.SearchText);
    }

    [Fact]
    public void Default_BlockType_IsText()
    {
        var block = new ContentBlock();
        Assert.Equal(ContentBlockType.Text, block.BlockType);
    }

    [Fact]
    public void Default_OrderIndex_IsZero()
    {
        var block = new ContentBlock();
        Assert.Equal(0, block.OrderIndex);
    }

    [Fact]
    public void Default_Id_IsZero()
    {
        var block = new ContentBlock();
        Assert.Equal(0, block.Id);
    }

    [Fact]
    public void Default_UserMessageVariantId_IsNull()
    {
        var block = new ContentBlock();
        Assert.Null(block.UserMessageVariantId);
    }

    [Fact]
    public void Default_AssistantMessageVariantId_IsNull()
    {
        var block = new ContentBlock();
        Assert.Null(block.AssistantMessageVariantId);
    }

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
    public void BlockType_CanBeSetToAnyValue(ContentBlockType type)
    {
        var block = new ContentBlock { BlockType = type };
        Assert.Equal(type, block.BlockType);
    }

    [Fact]
    public void Data_CanBeSetToJson()
    {
        var json = "{\"text\":\"hello world\"}";
        var block = new ContentBlock { Data = json };
        Assert.Equal(json, block.Data);
    }

    [Fact]
    public void IsApplied_CanBeSetToTrue()
    {
        var block = new ContentBlock { IsApplied = true };
        Assert.True(block.IsApplied);
    }

    [Fact]
    public void IsExecuted_CanBeSetToTrue()
    {
        var block = new ContentBlock { IsExecuted = true };
        Assert.True(block.IsExecuted);
    }
}

#endregion

#region UserMessage Tests

public class UserMessageTests
{
    [Fact]
    public void Default_Id_IsZero()
    {
        var msg = new UserMessage();
        Assert.Equal(0, msg.Id);
    }

    [Fact]
    public void Default_ContextId_IsZero()
    {
        var msg = new UserMessage();
        Assert.Equal(0, msg.ContextId);
    }

    [Fact]
    public void Default_OrderIndex_IsZero()
    {
        var msg = new UserMessage();
        Assert.Equal(0, msg.OrderIndex);
    }

    [Fact]
    public void Default_CreatedAt_IsZero()
    {
        var msg = new UserMessage();
        Assert.Equal(0, msg.CreatedAt);
    }

    [Fact]
    public void Navigation_Variants_Initialized()
    {
        var msg = new UserMessage();
        Assert.NotNull(msg.Variants);
        Assert.Empty(msg.Variants);
    }

    [Fact]
    public void OrderIndex_CanBeSet()
    {
        var msg = new UserMessage { OrderIndex = 5 };
        Assert.Equal(5, msg.OrderIndex);
    }

    [Fact]
    public void CreatedAt_CanBeSet()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var msg = new UserMessage { CreatedAt = now };
        Assert.Equal(now, msg.CreatedAt);
    }
}

#endregion

#region AssistantMessage Tests

public class AssistantMessageTests
{
    [Fact]
    public void Default_Id_IsZero()
    {
        var msg = new AssistantMessage();
        Assert.Equal(0, msg.Id);
    }

    [Fact]
    public void Default_ContextId_IsZero()
    {
        var msg = new AssistantMessage();
        Assert.Equal(0, msg.ContextId);
    }

    [Fact]
    public void Default_OrderIndex_IsZero()
    {
        var msg = new AssistantMessage();
        Assert.Equal(0, msg.OrderIndex);
    }

    [Fact]
    public void Default_CreatedAt_IsZero()
    {
        var msg = new AssistantMessage();
        Assert.Equal(0, msg.CreatedAt);
    }

    [Fact]
    public void Navigation_Variants_Initialized()
    {
        var msg = new AssistantMessage();
        Assert.NotNull(msg.Variants);
        Assert.Empty(msg.Variants);
    }

    [Fact]
    public void OrderIndex_CanBeSet()
    {
        var msg = new AssistantMessage { OrderIndex = 3 };
        Assert.Equal(3, msg.OrderIndex);
    }
}

#endregion

#region UserMessageVariant Tests

public class UserMessageVariantTests
{
    [Fact]
    public void Default_Id_IsZero()
    {
        var v = new UserMessageVariant();
        Assert.Equal(0, v.Id);
    }

    [Fact]
    public void Default_UserMessageId_IsZero()
    {
        var v = new UserMessageVariant();
        Assert.Equal(0, v.UserMessageId);
    }

    [Fact]
    public void Default_VariantIndex_IsZero()
    {
        var v = new UserMessageVariant();
        Assert.Equal(0, v.VariantIndex);
    }

    [Fact]
    public void Default_IsActive_IsTrue()
    {
        var v = new UserMessageVariant();
        Assert.True(v.IsActive);
    }

    [Fact]
    public void Default_CreatedAt_IsZero()
    {
        var v = new UserMessageVariant();
        Assert.Equal(0, v.CreatedAt);
    }

    [Fact]
    public void Navigation_ContentBlocks_Initialized()
    {
        var v = new UserMessageVariant();
        Assert.NotNull(v.ContentBlocks);
        Assert.Empty(v.ContentBlocks);
    }

    [Fact]
    public void Navigation_Files_Initialized()
    {
        var v = new UserMessageVariant();
        Assert.NotNull(v.Files);
        Assert.Empty(v.Files);
    }

    [Fact]
    public void IsActive_CanBeSetToFalse()
    {
        var v = new UserMessageVariant { IsActive = false };
        Assert.False(v.IsActive);
    }

    [Fact]
    public void VariantIndex_CanBeSet()
    {
        var v = new UserMessageVariant { VariantIndex = 3 };
        Assert.Equal(3, v.VariantIndex);
    }
}

#endregion

#region AssistantMessageVariant Tests

public class AssistantMessageVariantTests
{
    [Fact]
    public void Default_Id_IsZero()
    {
        var v = new AssistantMessageVariant();
        Assert.Equal(0, v.Id);
    }

    [Fact]
    public void Default_AssistantMessageId_IsZero()
    {
        var v = new AssistantMessageVariant();
        Assert.Equal(0, v.AssistantMessageId);
    }

    [Fact]
    public void Default_VariantIndex_IsZero()
    {
        var v = new AssistantMessageVariant();
        Assert.Equal(0, v.VariantIndex);
    }

    [Fact]
    public void Default_IsActive_IsTrue()
    {
        var v = new AssistantMessageVariant();
        Assert.True(v.IsActive);
    }

    [Fact]
    public void Default_AddedFeatures_IsNone()
    {
        var v = new AssistantMessageVariant();
        Assert.Equal(FeatureFlags.None, v.AddedFeatures);
    }

    [Fact]
    public void Default_RemovedFeatures_IsNone()
    {
        var v = new AssistantMessageVariant();
        Assert.Equal(FeatureFlags.None, v.RemovedFeatures);
    }

    [Fact]
    public void Navigation_ContentBlocks_Initialized()
    {
        var v = new AssistantMessageVariant();
        Assert.NotNull(v.ContentBlocks);
        Assert.Empty(v.ContentBlocks);
    }

    [Fact]
    public void Navigation_Files_Initialized()
    {
        var v = new AssistantMessageVariant();
        Assert.NotNull(v.Files);
        Assert.Empty(v.Files);
    }

    [Fact]
    public void IsActive_CanBeSetToFalse()
    {
        var v = new AssistantMessageVariant { IsActive = false };
        Assert.False(v.IsActive);
    }

    [Fact]
    public void AddedFeatures_CanBeCombined()
    {
        var v = new AssistantMessageVariant { AddedFeatures = FeatureFlags.DirectoryStructure | FeatureFlags.ChatHistory };
        Assert.True(v.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(v.AddedFeatures.HasFlag(FeatureFlags.ChatHistory));
        Assert.False(v.AddedFeatures.HasFlag(FeatureFlags.ProjectMd));
    }

    [Fact]
    public void RemovedFeatures_CanBeCombined()
    {
        var v = new AssistantMessageVariant { RemovedFeatures = FeatureFlags.CommitHistory | FeatureFlags.ProjectMd };
        Assert.True(v.RemovedFeatures.HasFlag(FeatureFlags.CommitHistory));
        Assert.True(v.RemovedFeatures.HasFlag(FeatureFlags.ProjectMd));
    }
}

#endregion

#region MessageFile Tests

public class MessageFileTests
{
    [Fact]
    public void Default_Id_IsZero()
    {
        var mf = new MessageFile();
        Assert.Equal(0, mf.Id);
    }

    [Fact]
    public void Default_UserMessageVariantId_IsNull()
    {
        var mf = new MessageFile();
        Assert.Null(mf.UserMessageVariantId);
    }

    [Fact]
    public void Default_AssistantMessageVariantId_IsNull()
    {
        var mf = new MessageFile();
        Assert.Null(mf.AssistantMessageVariantId);
    }

    [Fact]
    public void Default_RelativePath_IsEmptyString()
    {
        var mf = new MessageFile();
        Assert.Equal("", mf.RelativePath);
    }

    [Fact]
    public void RelativePath_CanBeSet()
    {
        var mf = new MessageFile { RelativePath = "src/app.ts" };
        Assert.Equal("src/app.ts", mf.RelativePath);
    }

    [Fact]
    public void UserMessageVariantId_CanBeSet()
    {
        var mf = new MessageFile { UserMessageVariantId = 7 };
        Assert.Equal(7, mf.UserMessageVariantId);
    }

    [Fact]
    public void AssistantMessageVariantId_CanBeSet()
    {
        var mf = new MessageFile { AssistantMessageVariantId = 9 };
        Assert.Equal(9, mf.AssistantMessageVariantId);
    }
}

#endregion

#region ContextFileState Tests

public class ContextFileStateTests
{
    [Fact]
    public void Default_WorkspaceId_IsZero()
    {
        var s = new ContextFileState();
        Assert.Equal(0, s.WorkspaceId);
    }

    [Fact]
    public void Default_ChatContextId_IsZero()
    {
        var s = new ContextFileState();
        Assert.Equal(0, s.ChatContextId);
    }

    [Fact]
    public void Default_RelativePath_IsEmptyString()
    {
        var s = new ContextFileState();
        Assert.Equal("", s.RelativePath);
    }

    [Fact]
    public void Default_Tag_IsPending()
    {
        var s = new ContextFileState();
        Assert.Equal(FileStateTag.Pending, s.Tag);
    }

    [Fact]
    public void Tag_CanBeSetToInQueue()
    {
        var s = new ContextFileState { Tag = FileStateTag.InQueue };
        Assert.Equal(FileStateTag.InQueue, s.Tag);
    }

    [Fact]
    public void Tag_CanBeSetToAdded()
    {
        var s = new ContextFileState { Tag = FileStateTag.Added };
        Assert.Equal(FileStateTag.Added, s.Tag);
    }

    [Fact]
    public void ChatContextId_Zero_MeansWorkspaceLevel()
    {
        var s = new ContextFileState { ChatContextId = 0 };
        Assert.Equal(0, s.ChatContextId);
    }
}

#endregion

#region ContextExpandedDir Tests

public class ContextExpandedDirTests
{
    [Fact]
    public void Default_WorkspaceId_IsZero()
    {
        var d = new ContextExpandedDir();
        Assert.Equal(0, d.WorkspaceId);
    }

    [Fact]
    public void Default_RelativePath_IsEmptyString()
    {
        var d = new ContextExpandedDir();
        Assert.Equal("", d.RelativePath);
    }

    [Fact]
    public void RelativePath_CanBeSet()
    {
        var d = new ContextExpandedDir { RelativePath = "src/components" };
        Assert.Equal("src/components", d.RelativePath);
    }

    [Fact]
    public void WorkspaceId_CanBeSet()
    {
        var d = new ContextExpandedDir { WorkspaceId = 5 };
        Assert.Equal(5, d.WorkspaceId);
    }
}

#endregion

#region Workspace Tests

public class WorkspaceTests
{
    [Fact]
    public void MaxCount_Is40()
    {
        Assert.Equal(40, Workspace.MaxCount);
    }

    [Fact]
    public void Default_Id_IsZero()
    {
        var w = new Workspace();
        Assert.Equal(0, w.Id);
    }

    [Fact]
    public void Default_Path_IsEmptyString()
    {
        var w = new Workspace();
        Assert.Equal("", w.Path);
    }

    [Fact]
    public void Default_LastOpened_IsZero()
    {
        var w = new Workspace();
        Assert.Equal(0, w.LastOpened);
    }

    [Fact]
    public void Default_Features_IsNone()
    {
        var w = new Workspace();
        Assert.Equal(FeatureFlags.None, w.Features);
    }

    [Fact]
    public void Navigation_FileStates_Initialized()
    {
        var w = new Workspace();
        Assert.NotNull(w.FileStates);
        Assert.Empty(w.FileStates);
    }

    [Fact]
    public void Navigation_ExpandedDirs_Initialized()
    {
        var w = new Workspace();
        Assert.NotNull(w.ExpandedDirs);
        Assert.Empty(w.ExpandedDirs);
    }

    [Fact]
    public void Navigation_Contexts_Initialized()
    {
        var w = new Workspace();
        Assert.NotNull(w.Contexts);
        Assert.Empty(w.Contexts);
    }

    [Fact]
    public void Path_CanBeSet()
    {
        var w = new Workspace { Path = "/home/user/project" };
        Assert.Equal("/home/user/project", w.Path);
    }

    [Fact]
    public void Features_CanBeSetToAll()
    {
        var w = new Workspace { Features = FeatureFlags.All };
        Assert.Equal(FeatureFlags.All, w.Features);
        Assert.True(w.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(w.Features.HasFlag(FeatureFlags.CommitHistory));
        Assert.True(w.Features.HasFlag(FeatureFlags.ProjectMd));
        Assert.True(w.Features.HasFlag(FeatureFlags.ChatHistory));
    }
}

#endregion

#region WorkspaceState Tests

public class WorkspaceStateTests
{
    [Fact]
    public void Default_FileStates_IsEmptyList()
    {
        var ws = new WorkspaceState();
        Assert.NotNull(ws.FileStates);
        Assert.Empty(ws.FileStates);
    }

    [Fact]
    public void Default_ExpandedDirs_IsEmptyList()
    {
        var ws = new WorkspaceState();
        Assert.NotNull(ws.ExpandedDirs);
        Assert.Empty(ws.ExpandedDirs);
    }

    [Fact]
    public void FileStates_CanBePopulated()
    {
        var ws = new WorkspaceState { FileStates = [("src/app.ts", FileStateTag.Added), ("README.md", FileStateTag.InQueue)] };
        Assert.Equal(2, ws.FileStates.Count);
        Assert.Equal("src/app.ts", ws.FileStates[0].RelativePath);
        Assert.Equal(FileStateTag.Added, ws.FileStates[0].Tag);
        Assert.Equal("README.md", ws.FileStates[1].RelativePath);
        Assert.Equal(FileStateTag.InQueue, ws.FileStates[1].Tag);
    }

    [Fact]
    public void ExpandedDirs_CanBePopulated()
    {
        var ws = new WorkspaceState { ExpandedDirs = ["src", "src/components"] };
        Assert.Equal(2, ws.ExpandedDirs.Count);
        Assert.Contains("src", ws.ExpandedDirs);
        Assert.Contains("src/components", ws.ExpandedDirs);
    }
}

#endregion

#region FileNode Tests

public class FileNodeTests
{
    [Fact]
    public void Default_Name_IsEmptyString()
    {
        var node = new FileNode();
        Assert.Equal("", node.Name);
    }

    [Fact]
    public void Default_Path_IsEmptyString()
    {
        var node = new FileNode();
        Assert.Equal("", node.Path);
    }

    [Fact]
    public void Default_Type_IsEmptyString()
    {
        var node = new FileNode();
        Assert.Equal("", node.Type);
    }

    [Fact]
    public void Default_Children_IsNull()
    {
        var node = new FileNode();
        Assert.Null(node.Children);
    }

    [Fact]
    public void Default_IsBinary_IsFalse()
    {
        var node = new FileNode();
        Assert.False(node.IsBinary);
    }

    [Fact]
    public void Default_IsHell_IsFalse()
    {
        var node = new FileNode();
        Assert.False(node.IsHell);
    }

    [Fact]
    public void Type_CanBeSetToFile()
    {
        var node = new FileNode { Type = "file" };
        Assert.Equal("file", node.Type);
    }

    [Fact]
    public void Type_CanBeSetToDirectory()
    {
        var node = new FileNode { Type = "directory" };
        Assert.Equal("directory", node.Type);
    }

    [Fact]
    public void Children_CanBeSetToNestedNodes()
    {
        var parent = new FileNode { Name = "src", Path = "/project/src", Type = "directory", Children = [new FileNode { Name = "app.ts", Path = "/project/src/app.ts", Type = "file" }, new FileNode { Name = "utils", Path = "/project/src/utils", Type = "directory" }] };
        Assert.NotNull(parent.Children);
        Assert.Equal(2, parent.Children.Count);
        Assert.Equal("file", parent.Children[0].Type);
        Assert.Equal("directory", parent.Children[1].Type);
    }

    [Fact]
    public void IsBinary_CanBeSetToTrue()
    {
        var node = new FileNode { IsBinary = true };
        Assert.True(node.IsBinary);
    }

    [Fact]
    public void IsHell_CanBeSetToTrue()
    {
        var node = new FileNode { IsHell = true };
        Assert.True(node.IsHell);
    }
}

#endregion

#region FileResults Tests

public class FileReadResultTests
{
    [Fact]
    public void Default_Exists_IsFalse()
    {
        var r = new FileReadResult();
        Assert.False(r.Exists);
    }

    [Fact]
    public void Default_Error_IsFalse()
    {
        var r = new FileReadResult();
        Assert.False(r.Error);
    }

    [Fact]
    public void Default_Content_IsNull()
    {
        var r = new FileReadResult();
        Assert.Null(r.Content);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var r = new FileReadResult { Exists = true, Error = false, Content = "hello" };
        Assert.True(r.Exists);
        Assert.False(r.Error);
        Assert.Equal("hello", r.Content);
    }
}

public class FileOperationResultTests
{
    [Fact]
    public void Default_Success_IsFalse()
    {
        var r = new FileOperationResult();
        Assert.False(r.Success);
    }

    [Fact]
    public void Default_Error_IsNull()
    {
        var r = new FileOperationResult();
        Assert.Null(r.Error);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var r = new FileOperationResult { Success = true, Error = null };
        Assert.True(r.Success);
        Assert.Null(r.Error);
    }

    [Fact]
    public void Error_CanBeSetToMessage()
    {
        var r = new FileOperationResult { Success = false, Error = "Permission denied" };
        Assert.False(r.Success);
        Assert.Equal("Permission denied", r.Error);
    }
}

public class LineCountResultTests
{
    [Fact]
    public void Default_Lines_IsZero()
    {
        var r = new LineCountResult();
        Assert.Equal(0, r.Lines);
    }

    [Fact]
    public void Default_Tokens_IsZero()
    {
        var r = new LineCountResult();
        Assert.Equal(0, r.Tokens);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var r = new LineCountResult { Lines = 100, Tokens = 5000 };
        Assert.Equal(100, r.Lines);
        Assert.Equal(5000, r.Tokens);
    }
}

#endregion

#region Record Tests

public class FileStateEntryTests
{
    [Fact]
    public void Constructor_SetsProperties()
    {
        var entry = new FileStateEntry("/project/src/app.ts", FileStateTag.Added);
        Assert.Equal("/project/src/app.ts", entry.AbsolutePath);
        Assert.Equal(FileStateTag.Added, entry.Tag);
    }

    [Fact]
    public void Record_Equality_ByValue()
    {
        var a = new FileStateEntry("/a.ts", FileStateTag.Pending);
        var b = new FileStateEntry("/a.ts", FileStateTag.Pending);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Record_Inequality_DifferentPath()
    {
        var a = new FileStateEntry("/a.ts", FileStateTag.Pending);
        var b = new FileStateEntry("/b.ts", FileStateTag.Pending);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Record_Inequality_DifferentTag()
    {
        var a = new FileStateEntry("/a.ts", FileStateTag.Pending);
        var b = new FileStateEntry("/a.ts", FileStateTag.Added);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Record_WithExpression_Works()
    {
        var original = new FileStateEntry("/a.ts", FileStateTag.Pending);
        FileStateEntry modified = original with { Tag = FileStateTag.Added };
        Assert.Equal("/a.ts", modified.AbsolutePath);
        Assert.Equal(FileStateTag.Added, modified.Tag);
        Assert.Equal(FileStateTag.Pending, original.Tag);
    }
}

public class DirExpandedEntryTests
{
    [Fact]
    public void Constructor_SetsProperties()
    {
        var entry = new DirExpandedEntry("/project/src", true);
        Assert.Equal("/project/src", entry.AbsolutePath);
        Assert.True(entry.Expanded);
    }

    [Fact]
    public void Record_Equality_ByValue()
    {
        var a = new DirExpandedEntry("/src", true);
        var b = new DirExpandedEntry("/src", true);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Record_Inequality_DifferentExpanded()
    {
        var a = new DirExpandedEntry("/src", true);
        var b = new DirExpandedEntry("/src", false);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Record_WithExpression_Works()
    {
        var original = new DirExpandedEntry("/src", false);
        DirExpandedEntry modified = original with { Expanded = true };
        Assert.Equal("/src", modified.AbsolutePath);
        Assert.True(modified.Expanded);
        Assert.False(original.Expanded);
    }
}

#endregion

#region Enum Tests

public class ChatRoleTests
{
    [Fact]
    public void User_HasValue0()
    {
        Assert.Equal(0, (int)ChatRole.User);
    }

    [Fact]
    public void Assistant_HasValue1()
    {
        Assert.Equal(1, (int)ChatRole.Assistant);
    }

    [Fact]
    public void HasExactlyTwoValues()
    {
        ChatRole[] values = Enum.GetValues<ChatRole>();
        Assert.Equal(2, values.Length);
    }
}

public class ChatModeTests
{
    [Fact]
    public void Coding_HasValue0()
    {
        Assert.Equal(0, (int)ChatMode.Coding);
    }

    [Fact]
    public void Planning_HasValue1()
    {
        Assert.Equal(1, (int)ChatMode.Planning);
    }

    [Fact]
    public void Initialize_HasValue2()
    {
        Assert.Equal(2, (int)ChatMode.Initialize);
    }

    [Fact]
    public void HasExactlyThreeValues()
    {
        ChatMode[] values = Enum.GetValues<ChatMode>();
        Assert.Equal(3, values.Length);
    }
}

public class ContentBlockTypeTests
{
    [Theory]
    [InlineData(ContentBlockType.Text, 0)]
    [InlineData(ContentBlockType.FileDelete, 1)]
    [InlineData(ContentBlockType.FileReplace, 2)]
    [InlineData(ContentBlockType.FileCreate, 3)]
    [InlineData(ContentBlockType.ShellCommand, 4)]
    [InlineData(ContentBlockType.Commit, 5)]
    [InlineData(ContentBlockType.FileMove, 6)]
    [InlineData(ContentBlockType.FileCopy, 7)]
    [InlineData(ContentBlockType.Grep, 8)]
    [InlineData(ContentBlockType.Find, 9)]
    [InlineData(ContentBlockType.Include, 10)]
    [InlineData(ContentBlockType.Task, 11)]
    [InlineData(ContentBlockType.FeatureRequest, 12)]
    [InlineData(ContentBlockType.Review, 13)]
    public void HasExpectedValue(ContentBlockType type, int expected)
    {
        Assert.Equal(expected, (int)type);
    }

    [Fact]
    public void HasExactlyFourteenValues()
    {
        ContentBlockType[] values = Enum.GetValues<ContentBlockType>();
        Assert.Equal(14, values.Length);
    }
}

public class SubContextTypeTests
{
    [Fact]
    public void None_HasValue0()
    {
        Assert.Equal(0, (int)SubContextType.None);
    }

    [Fact]
    public void Task_HasValue1()
    {
        Assert.Equal(1, (int)SubContextType.Task);
    }

    [Fact]
    public void Review_HasValue2()
    {
        Assert.Equal(2, (int)SubContextType.Review);
    }

    [Fact]
    public void HasExactlyThreeValues()
    {
        SubContextType[] values = Enum.GetValues<SubContextType>();
        Assert.Equal(3, values.Length);
    }
}

public class FileStateTagTests
{
    [Fact]
    public void Pending_HasValue0()
    {
        Assert.Equal(0, (int)FileStateTag.Pending);
    }

    [Fact]
    public void InQueue_HasValue1()
    {
        Assert.Equal(1, (int)FileStateTag.InQueue);
    }

    [Fact]
    public void Added_HasValue2()
    {
        Assert.Equal(2, (int)FileStateTag.Added);
    }

    [Fact]
    public void HasExactlyThreeValues()
    {
        FileStateTag[] values = Enum.GetValues<FileStateTag>();
        Assert.Equal(3, values.Length);
    }
}

public class FeatureFlagsTests
{
    [Fact]
    public void None_IsZero()
    {
        Assert.Equal(0, (int)FeatureFlags.None);
    }

    [Fact]
    public void DirectoryStructure_IsBit0()
    {
        Assert.Equal(1, (int)FeatureFlags.DirectoryStructure);
    }

    [Fact]
    public void CommitHistory_IsBit1()
    {
        Assert.Equal(2, (int)FeatureFlags.CommitHistory);
    }

    [Fact]
    public void ProjectMd_IsBit2()
    {
        Assert.Equal(4, (int)FeatureFlags.ProjectMd);
    }

    [Fact]
    public void ChatHistory_IsBit3()
    {
        Assert.Equal(8, (int)FeatureFlags.ChatHistory);
    }

    [Fact]
    public void All_IsCombinationOfAllFlags()
    {
        FeatureFlags expected = FeatureFlags.DirectoryStructure | FeatureFlags.CommitHistory | FeatureFlags.ProjectMd | FeatureFlags.ChatHistory;
        Assert.Equal(expected, FeatureFlags.All);
    }

    [Fact]
    public void All_HasValue15()
    {
        Assert.Equal(15, (int)FeatureFlags.All);
    }

    [Fact]
    public void Flags_CanBeCombined()
    {
        FeatureFlags combined = FeatureFlags.DirectoryStructure | FeatureFlags.ChatHistory;
        Assert.True(combined.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(combined.HasFlag(FeatureFlags.ChatHistory));
        Assert.False(combined.HasFlag(FeatureFlags.CommitHistory));
        Assert.False(combined.HasFlag(FeatureFlags.ProjectMd));
    }

    [Fact]
    public void Flags_CanBeRemoved()
    {
        var all = FeatureFlags.All;
        FeatureFlags removed = all & ~FeatureFlags.ProjectMd;
        Assert.False(removed.HasFlag(FeatureFlags.ProjectMd));
        Assert.True(removed.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(removed.HasFlag(FeatureFlags.CommitHistory));
        Assert.True(removed.HasFlag(FeatureFlags.ChatHistory));
    }

    [Fact]
    public void None_HasNoFlags()
    {
        var none = FeatureFlags.None;
        Assert.False(none.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.False(none.HasFlag(FeatureFlags.CommitHistory));
        Assert.False(none.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(none.HasFlag(FeatureFlags.ChatHistory));
    }

    [Fact]
    public void IsFlagsEnum()
    {
        Type type = typeof(FeatureFlags);
        Assert.NotNull(type.GetCustomAttributes(typeof(FlagsAttribute), false));
        Assert.NotEmpty(type.GetCustomAttributes(typeof(FlagsAttribute), false));
    }
}

#endregion

#region PromptModels Tests

public class FileContextDtoTests
{
    [Fact]
    public void Default_Path_IsEmptyString()
    {
        var dto = new FileContextDto();
        Assert.Equal("", dto.Path);
    }

    [Fact]
    public void Default_Content_IsEmptyString()
    {
        var dto = new FileContextDto();
        Assert.Equal("", dto.Content);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var dto = new FileContextDto { Path = "src/app.ts", Content = "console.log('hi');" };
        Assert.Equal("src/app.ts", dto.Path);
        Assert.Equal("console.log('hi');", dto.Content);
    }
}

public class BuildPromptRequestTests
{
    [Fact]
    public void Default_WorkspaceId_IsZero()
    {
        var req = new BuildPromptRequest();
        Assert.Equal(0, req.WorkspaceId);
    }

    [Fact]
    public void Default_UserMessage_IsEmptyString()
    {
        var req = new BuildPromptRequest();
        Assert.Equal("", req.UserMessage);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var req = new BuildPromptRequest { WorkspaceId = 5, UserMessage = "Fix the bug" };
        Assert.Equal(5, req.WorkspaceId);
        Assert.Equal("Fix the bug", req.UserMessage);
    }
}

public class AcknowledgePasteRequestTests
{
    [Fact]
    public void Default_WorkspaceId_IsZero()
    {
        var req = new AcknowledgePasteRequest();
        Assert.Equal(0, req.WorkspaceId);
    }

    [Fact]
    public void WorkspaceId_CanBeSet()
    {
        var req = new AcknowledgePasteRequest { WorkspaceId = 3 };
        Assert.Equal(3, req.WorkspaceId);
    }
}

public class ResetPromptSessionRequestTests
{
    [Fact]
    public void Default_WorkspaceId_IsZero()
    {
        var req = new ResetPromptSessionRequest();
        Assert.Equal(0, req.WorkspaceId);
    }

    [Fact]
    public void WorkspaceId_CanBeSet()
    {
        var req = new ResetPromptSessionRequest { WorkspaceId = 7 };
        Assert.Equal(7, req.WorkspaceId);
    }
}

public class ChatModeInfoTests
{
    [Fact]
    public void Default_Id_IsEmptyString()
    {
        var info = new ChatModeInfo();
        Assert.Equal("", info.Id);
    }

    [Fact]
    public void Default_Label_IsEmptyString()
    {
        var info = new ChatModeInfo();
        Assert.Equal("", info.Label);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var info = new ChatModeInfo { Id = "coding", Label = "Coding Mode" };
        Assert.Equal("coding", info.Id);
        Assert.Equal("Coding Mode", info.Label);
    }
}

public class PromptTemplateTests
{
    [Fact]
    public void Default_Indices_IsNull()
    {
        var t = new PromptTemplate();
        Assert.Null(t.Indices);
    }

    [Fact]
    public void Default_Template_IsEmptyString()
    {
        var t = new PromptTemplate();
        Assert.Equal("", t.Template);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var t = new PromptTemplate { Indices = new[] { 0, 1, 2 }, Template = "Hello {{name}}" };
        Assert.NotNull(t.Indices);
        Assert.Equal("Hello {{name}}", t.Template);
    }
}

public class ChatModeConfigTests
{
    [Fact]
    public void Default_Id_IsEmptyString()
    {
        var config = new ChatModeConfig();
        Assert.Equal("", config.Id);
    }

    [Fact]
    public void Default_Label_IsEmptyString()
    {
        var config = new ChatModeConfig();
        Assert.Equal("", config.Label);
    }

    [Fact]
    public void Default_Prompts_IsEmptyList()
    {
        var config = new ChatModeConfig();
        Assert.NotNull(config.Prompts);
        Assert.Empty(config.Prompts);
    }

    [Fact]
    public void Prompts_CanBePopulated()
    {
        var config = new ChatModeConfig { Id = "coding", Label = "Coding", Prompts = [new PromptTemplate { Template = "System prompt" }, new PromptTemplate { Template = "User prompt" }] };
        Assert.Equal(2, config.Prompts.Count);
        Assert.Equal("System prompt", config.Prompts[0].Template);
        Assert.Equal("User prompt", config.Prompts[1].Template);
    }
}

#endregion

#region EF Core Model Configuration Tests

public class EfCoreModelConfigurationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _db;

    public EfCoreModelConfigurationTests()
    {
        (_db, _connection) = TestHelpers.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Workspace_UniquePathIndex_ThrowsOnDuplicate()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _db.Workspaces.Add(new Workspace { Path = "/unique/path", LastOpened = now });
        await _db.SaveChangesAsync();

        _db.Workspaces.Add(new Workspace { Path = "/unique/path", LastOpened = now + 1 });
        await Assert.ThrowsAnyAsync<Exception>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Workspace_DifferentPaths_Succeed()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _db.Workspaces.Add(new Workspace { Path = "/path/a", LastOpened = now });
        _db.Workspaces.Add(new Workspace { Path = "/path/b", LastOpened = now });
        await _db.SaveChangesAsync();
        Assert.Equal(2, await _db.Workspaces.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_Workspace_DeletesContexts()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-test", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        _db.Workspaces.Remove(ws);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.ChatContexts.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_Workspace_DeletesFileStates()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-fs", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        _db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 0, RelativePath = "file.ts", Tag = FileStateTag.Added });
        await _db.SaveChangesAsync();

        _db.Workspaces.Remove(ws);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.ContextFileStates.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_Workspace_DeletesExpandedDirs()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-ed", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        _db.ContextExpandedDirs.Add(new ContextExpandedDir { WorkspaceId = ws.Id, RelativePath = "src" });
        await _db.SaveChangesAsync();

        _db.Workspaces.Remove(ws);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.ContextExpandedDirs.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_ChatContext_DeletesUserMessages()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-msg", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        _db.UserMessages.Add(new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now });
        await _db.SaveChangesAsync();

        _db.ChatContexts.Remove(ctx);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.UserMessages.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_UserMessage_DeletesVariants()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-var", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        _db.UserMessageVariants.Add(new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now });
        await _db.SaveChangesAsync();

        _db.UserMessages.Remove(msg);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.UserMessageVariants.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_UserMessageVariant_DeletesContentBlocks()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-blk", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        var variant = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        _db.ContentBlocks.Add(new ContentBlock { UserMessageVariantId = variant.Id, BlockType = ContentBlockType.Text, OrderIndex = 0, Data = "{\"text\":\"hi\"}" });
        await _db.SaveChangesAsync();

        _db.UserMessageVariants.Remove(variant);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.ContentBlocks.CountAsync());
    }

    [Fact]
    public async Task CascadeDelete_UserMessageVariant_DeletesMessageFiles()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cascade-mf", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        var variant = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        _db.MessageFiles.Add(new MessageFile { UserMessageVariantId = variant.Id, RelativePath = "a.ts" });
        await _db.SaveChangesAsync();

        _db.UserMessageVariants.Remove(variant);
        await _db.SaveChangesAsync();
        Assert.Equal(0, await _db.MessageFiles.CountAsync());
    }

    [Fact]
    public async Task MessageFile_UniqueConstraint_UserVariantAndPath()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/mf-unique", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        var variant = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        _db.MessageFiles.Add(new MessageFile { UserMessageVariantId = variant.Id, RelativePath = "dup.ts" });
        await _db.SaveChangesAsync();

        _db.MessageFiles.Add(new MessageFile { UserMessageVariantId = variant.Id, RelativePath = "dup.ts" });
        await Assert.ThrowsAnyAsync<Exception>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task MessageFile_SamePath_DifferentVariants_Succeed()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/mf-diffvar", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        var v1 = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        var v2 = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 1, IsActive = false, CreatedAt = now };
        _db.UserMessageVariants.AddRange(v1, v2);
        await _db.SaveChangesAsync();

        _db.MessageFiles.Add(new MessageFile { UserMessageVariantId = v1.Id, RelativePath = "same.ts" });
        _db.MessageFiles.Add(new MessageFile { UserMessageVariantId = v2.Id, RelativePath = "same.ts" });
        await _db.SaveChangesAsync();
        Assert.Equal(2, await _db.MessageFiles.CountAsync());
    }

    [Fact]
    public async Task ContextFileState_CompositeKey_Enforced()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cfs-key", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        _db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 0, RelativePath = "file.ts", Tag = FileStateTag.Pending });
        await _db.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            _db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 0, RelativePath = "file.ts", Tag = FileStateTag.Added });
            await _db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task ContextFileState_SamePath_DifferentContext_Succeed()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cfs-diffctx", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        _db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 0, RelativePath = "file.ts", Tag = FileStateTag.Pending });
        _db.ContextFileStates.Add(new ContextFileState { WorkspaceId = ws.Id, ChatContextId = 1, RelativePath = "file.ts", Tag = FileStateTag.Added });
        await _db.SaveChangesAsync();
        Assert.Equal(2, await _db.ContextFileStates.CountAsync());
    }

    [Fact]
    public async Task ContextExpandedDir_CompositeKey_Enforced()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/ced-key", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        _db.ContextExpandedDirs.Add(new ContextExpandedDir { WorkspaceId = ws.Id, RelativePath = "src" });
        await _db.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            _db.ContextExpandedDirs.Add(new ContextExpandedDir { WorkspaceId = ws.Id, RelativePath = "src" });
            await _db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task ContextExpandedDir_SamePath_DifferentWorkspace_Succeed()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws1 = new Workspace { Path = "/ced-ws1", LastOpened = now };
        var ws2 = new Workspace { Path = "/ced-ws2", LastOpened = now };
        _db.Workspaces.AddRange(ws1, ws2);
        await _db.SaveChangesAsync();

        _db.ContextExpandedDirs.Add(new ContextExpandedDir { WorkspaceId = ws1.Id, RelativePath = "src" });
        _db.ContextExpandedDirs.Add(new ContextExpandedDir { WorkspaceId = ws2.Id, RelativePath = "src" });
        await _db.SaveChangesAsync();
        Assert.Equal(2, await _db.ContextExpandedDirs.CountAsync());
    }

    [Fact]
    public async Task ContentBlock_DefaultValues_PersistedCorrectly()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/cb-defaults", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new UserMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.UserMessages.Add(msg);
        await _db.SaveChangesAsync();

        var variant = new UserMessageVariant { UserMessageId = msg.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        var block = new ContentBlock { UserMessageVariantId = variant.Id, BlockType = ContentBlockType.Text, OrderIndex = 0, Data = "{\"text\":\"test\"}" };
        _db.ContentBlocks.Add(block);
        await _db.SaveChangesAsync();

        ContentBlock loaded = await _db.ContentBlocks.FirstAsync();
        Assert.False(loaded.IsApplied);
        Assert.False(loaded.IsExecuted);
        Assert.Equal("", loaded.SearchText);
    }

    [Fact]
    public async Task ChatContext_ParentContext_SelfReferencingFK_Works()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/parent-ctx", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var parent = new ChatContext { WorkspaceId = ws.Id, Title = "Parent", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(parent);
        await _db.SaveChangesAsync();

        var child = new ChatContext
        {
            WorkspaceId = ws.Id,
            Title = "Child",
            CreatedAt = now,
            UpdatedAt = now,
            ParentContextId = parent.Id
        };
        _db.ChatContexts.Add(child);
        await _db.SaveChangesAsync();

        ChatContext loadedChild = await _db.ChatContexts.Include(c => c.ParentContext).FirstAsync(c => c.Title == "Child");
        Assert.NotNull(loadedChild.ParentContext);
        Assert.Equal("Parent", loadedChild.ParentContext!.Title);
    }

    [Fact]
    public async Task FullEntityGraph_CanBeCreatedAndQueried()
    {
        (HellDbContext context, SqliteConnection connection, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        try
        {
            Workspace? workspace = await context.Workspaces.FindAsync(data.WorkspaceId);
            Assert.NotNull(workspace);

            ChatContext? chatCtx = await context.ChatContexts.Include(c => c.UserMessages).FirstOrDefaultAsync(c => c.Id == data.ContextId);
            Assert.NotNull(chatCtx);
            Assert.Single(chatCtx!.UserMessages);

            UserMessageVariant? variant = await context.UserMessageVariants.Include(v => v.ContentBlocks).FirstOrDefaultAsync(v => v.Id == data.VariantId);
            Assert.NotNull(variant);
            Assert.Equal(2, variant!.ContentBlocks.Count);

            List<ContentBlock> blocks = await context.ContentBlocks.Where(b => b.UserMessageVariantId == data.VariantId).OrderBy(b => b.OrderIndex).ToListAsync();
            Assert.Equal("hello", blocks[0].SearchText);
            Assert.Equal("world", blocks[1].SearchText);
        }
        finally
        {
            await context.DisposeAsync();
            connection.Dispose();
        }
    }

    [Fact]
    public async Task Workspace_Features_PersistCorrectly()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/features-test", LastOpened = now, Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        Workspace loaded = await _db.Workspaces.FirstAsync();
        Assert.True(loaded.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(loaded.Features.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(loaded.Features.HasFlag(FeatureFlags.CommitHistory));
        Assert.False(loaded.Features.HasFlag(FeatureFlags.ChatHistory));
    }

    [Fact]
    public async Task AssistantMessageVariant_FeatureDiffs_PersistCorrectly()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ws = new Workspace { Path = "/feat-diff", LastOpened = now };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();

        var ctx = new ChatContext { WorkspaceId = ws.Id, Title = "T", CreatedAt = now, UpdatedAt = now };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();

        var msg = new AssistantMessage { ContextId = ctx.Id, OrderIndex = 0, CreatedAt = now };
        _db.AssistantMessages.Add(msg);
        await _db.SaveChangesAsync();

        var variant = new AssistantMessageVariant
        {
            AssistantMessageId = msg.Id,
            VariantIndex = 0,
            IsActive = true,
            CreatedAt = now,
            AddedFeatures = FeatureFlags.DirectoryStructure,
            RemovedFeatures = FeatureFlags.CommitHistory
        };
        _db.AssistantMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        AssistantMessageVariant loaded = await _db.AssistantMessageVariants.FirstAsync();
        Assert.Equal(FeatureFlags.DirectoryStructure, loaded.AddedFeatures);
        Assert.Equal(FeatureFlags.CommitHistory, loaded.RemovedFeatures);
    }
}

#endregion