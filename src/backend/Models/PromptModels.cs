namespace Hell.Backend.Models;

public class FileContextDto
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
}

public class BuildPromptRequest
{
    public long WorkspaceId { get; set; }
    public string UserMessage { get; set; } = "";
    public long? ContextId { get; set; }
}

public class AcknowledgePasteRequest
{
    public long WorkspaceId { get; set; }
}

public class ResetPromptSessionRequest
{
    public long WorkspaceId { get; set; }
}

public class ChatModeInfo
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
}

public class PromptTemplate
{
    public object? Indices { get; set; }
    public string Template { get; set; } = "";
}

public class ChatModeConfig
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public List<PromptTemplate> Prompts { get; set; } = [];
}