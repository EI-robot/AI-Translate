namespace AITranslate.Core.History;

public sealed class HistoryRecord
{
    public long Id { get; set; }
    public string SourceText { get; set; } = string.Empty;
    public string SourceLang { get; set; } = string.Empty;
    public string TargetLang { get; set; } = string.Empty;
    public string SceneId { get; set; } = string.Empty;
    public string ResultsJson { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
