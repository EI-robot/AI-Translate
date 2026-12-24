namespace AITranslate.Core.Models;

public sealed class GlossaryEntry
{
    public string SourceTerm { get; set; } = string.Empty;
    public string TargetTerm { get; set; } = string.Empty;
    public string? SourceLanguage { get; set; }
    public string? TargetLanguage { get; set; }
    public string? Note { get; set; }
    public bool IsEnabled { get; set; } = true;
}
