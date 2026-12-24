namespace AITranslate.Core.Models;

public sealed class ScenePrompt
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public bool IsDefault { get; set; }
    public List<ChatMessageItem> Messages { get; set; } = [];
}
