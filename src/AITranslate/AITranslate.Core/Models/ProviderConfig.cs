namespace AITranslate.Core.Models;

public sealed class ProviderConfig
{
    public string Id { get; set; } = string.Empty;
    public string PresetId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public LlmProtocolKind Protocol { get; set; } = LlmProtocolKind.OpenAICompatible;
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public List<string> AvailableModels { get; set; } = [];
    public bool IsEnabled { get; set; } = true;
    public int SortOrder { get; set; }
    public bool SupportsVision { get; set; }
    public double Temperature { get; set; } = 0.3;
    public bool SendTemperature { get; set; } = true;
    public string? ExtraBodyJson { get; set; }
}
