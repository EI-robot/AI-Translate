using System.Globalization;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.UI.Services;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class TranslationCardViewModel : ObservableObject
{
    private readonly IPlatformClipboardService _clipboardService;
    private readonly IPlatformTtsService _ttsService;
    private readonly ITtsOrchestrator? _ttsOrchestrator;
    private readonly Func<TranslationCardViewModel, Task> _retryHandler;
    private readonly TimeSpan _copyFeedbackDuration;
    private readonly IUiDispatcher _uiDispatcher;

    private CancellationTokenSource? _copyFeedbackCts;
    private bool _isReasoningTimerFrozen;

    public TranslationCardViewModel(
        string providerId,
        string? presetId,
        string displayName,
        string model,
        int sortOrder,
        IPlatformClipboardService clipboardService,
        IPlatformTtsService ttsService,
        Func<TranslationCardViewModel, Task> retryHandler,
        string targetLanguage = LanguageCode.Auto,
        ITtsOrchestrator? ttsOrchestrator = null,
        TimeSpan? copyFeedbackDuration = null,
        IUiDispatcher? uiDispatcher = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        ProviderId = providerId;
        DisplayName = displayName;
        Model = model ?? string.Empty;
        SortOrder = sortOrder;
        TargetLanguage = targetLanguage;

        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _ttsService = ttsService ?? throw new ArgumentNullException(nameof(ttsService));
        _ttsOrchestrator = ttsOrchestrator;
        _retryHandler = retryHandler ?? throw new ArgumentNullException(nameof(retryHandler));
        _copyFeedbackDuration = copyFeedbackDuration is { TotalMilliseconds: > 0 } duration
            ? duration
            : TimeSpan.FromMilliseconds(1500);
        _uiDispatcher = uiDispatcher ?? new InlineUiDispatcher();

        var (colorHex, glyph) = ResolveBrandStyle(presetId, displayName);
        BrandColorHex = colorHex;
        BrandGlyph = glyph;
        BrandBrush = ParseBrush(colorHex);
    }

    public string ProviderId { get; }

    public string DisplayName { get; }

    public string Model { get; }

    public int SortOrder { get; }

    public string BrandColorHex { get; }

    public string BrandGlyph { get; }

    public IBrush BrandBrush { get; }

    [ObservableProperty]
    private string _targetLanguage = LanguageCode.Auto;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStreaming))]
    [NotifyPropertyChangedFor(nameof(IsWaitingForFirstChunk))]
    [NotifyPropertyChangedFor(nameof(MetricsSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetrics))]
    private ProviderTranslationStatus _status = ProviderTranslationStatus.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReasoning))]
    private string _reasoningText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContent))]
    [NotifyPropertyChangedFor(nameof(IsWaitingForFirstChunk))]
    private string _contentText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetricsSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetrics))]
    private long _elapsedMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReasoningDurationLabel))]
    [NotifyPropertyChangedFor(nameof(HasReasoningDuration))]
    private long _reasoningElapsedMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetricsSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetrics))]
    private LlmUsage? _usage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(IsWaitingForFirstChunk))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReasoningChevron))]
    private bool _isReasoningExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CollapseChevron))]
    private bool _isCollapsed;

    [ObservableProperty]
    private bool _justCopied;

    public bool IsStreaming =>
        Status is ProviderTranslationStatus.Pending or ProviderTranslationStatus.Streaming;

    public bool IsWaitingForFirstChunk =>
        IsStreaming && !HasContent && !HasError;

    public bool HasReasoning => !string.IsNullOrWhiteSpace(ReasoningText);

    public bool HasContent => !string.IsNullOrEmpty(ContentText);

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string CollapseChevron => IsCollapsed ? "▸" : "▾";

    public string ReasoningChevron => IsReasoningExpanded ? "▾" : "▸";

    public string ReasoningDurationLabel =>
        ReasoningElapsedMs >= 100
            ? $"{(ReasoningElapsedMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)}s"
            : string.Empty;

    public bool HasReasoningDuration => !string.IsNullOrEmpty(ReasoningDurationLabel);

    public string MetricsSummary
    {
        get
        {
            var hasLatency = ElapsedMs > 0 || Status == ProviderTranslationStatus.Completed;
            var hasTokens = Usage is { TotalTokens: > 0 };

            if (hasLatency && hasTokens)
            {
                return $"{ElapsedMs}ms · {Usage!.TotalTokens} tok";
            }

            if (hasLatency)
            {
                return $"{ElapsedMs}ms";
            }

            if (hasTokens)
            {
                return $"{Usage!.TotalTokens} tok";
            }

            return string.Empty;
        }
    }

    public bool HasMetrics => !string.IsNullOrEmpty(MetricsSummary);

    public void ApplyUpdate(ProviderTranslationUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        var nextContent = update.ContentText ?? string.Empty;
        var nextReasoning = update.ReasoningText ?? string.Empty;
        var hasNextContent = !string.IsNullOrEmpty(nextContent);
        var hasNextReasoning = !string.IsNullOrWhiteSpace(nextReasoning);
        var isTerminal = update.Status is ProviderTranslationStatus.Completed
            or ProviderTranslationStatus.Failed
            or ProviderTranslationStatus.Cancelled;

        if (!_isReasoningTimerFrozen)
        {
            if (hasNextReasoning && !hasNextContent && !isTerminal)
            {
                if (update.ElapsedMs > ReasoningElapsedMs)
                {
                    ReasoningElapsedMs = update.ElapsedMs;
                }
            }
            else if (hasNextContent || isTerminal)
            {
                if (hasNextReasoning && ReasoningElapsedMs == 0 && update.ElapsedMs > 0)
                {
                    ReasoningElapsedMs = update.ElapsedMs;
                }

                _isReasoningTimerFrozen = true;
            }
        }

        Status = update.Status;
        ContentText = nextContent;
        ReasoningText = nextReasoning;
        ElapsedMs = update.ElapsedMs;
        Usage = update.Usage;
        ErrorMessage = update.ErrorMessage;
    }

    public void ResetForRetry(string targetLanguage)
    {
        CancelCopyFeedbackTimer();
        _isReasoningTimerFrozen = false;
        TargetLanguage = targetLanguage;
        Status = ProviderTranslationStatus.Pending;
        ContentText = string.Empty;
        ReasoningText = string.Empty;
        ElapsedMs = 0;
        ReasoningElapsedMs = 0;
        Usage = null;
        ErrorMessage = null;
        JustCopied = false;
    }

    [RelayCommand]
    private async Task CopyPureContentAsync(CancellationToken cancellationToken = default)
    {
        // Review Focus #2: strictly copy pure ContentText.Trim(); never leak ReasoningText or ErrorMessage.
        var pureText = (ContentText ?? string.Empty).Trim();
        if (pureText.Length == 0)
        {
            return;
        }

        await _clipboardService.SetTextAsync(pureText, cancellationToken);

        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _copyFeedbackCts, cts);
        CancelAndDispose(previous);

        _uiDispatcher.Post(() => JustCopied = true);
        _ = ResetJustCopiedAfterDelayAsync(cts);
    }

    private async Task ResetJustCopiedAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_copyFeedbackDuration, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested)
            {
                _uiDispatcher.Post(() => JustCopied = false);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by a subsequent copy or card retry.
        }
        finally
        {
            Interlocked.CompareExchange(ref _copyFeedbackCts, null, cts);
            cts.Dispose();
        }
    }

    private void CancelCopyFeedbackTimer()
    {
        var previous = Interlocked.Exchange(ref _copyFeedbackCts, null);
        CancelAndDispose(previous);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by completing task.
        }
    }

    [RelayCommand]
    private Task RetryAsync() => _retryHandler(this);

    [RelayCommand]
    private async Task SpeakAsync(CancellationToken cancellationToken = default)
    {
        var pureText = (ContentText ?? string.Empty).Trim();
        if (pureText.Length == 0)
        {
            return;
        }

        if (_ttsOrchestrator is not null)
        {
            await _ttsOrchestrator.SpeakAsync(pureText, TargetLanguage, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _ttsService.SpeakAsync(pureText, TargetLanguage, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private void ToggleReasoning()
    {
        IsReasoningExpanded = !IsReasoningExpanded;
    }

    [RelayCommand]
    private void ToggleCollapsed()
    {
        IsCollapsed = !IsCollapsed;
    }

    public static (string BrandColorHex, string BrandGlyph) ResolveBrandStyle(string? presetId, string? displayName)
    {
        var key = (presetId ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "deepseek" => ("#4D6BFE", "D"),
            "gemini" => ("#1A73E8", "G"),
            "claude" => ("#D97757", "C"),
            "openai" => ("#10A37F", "O"),
            "qwen" => ("#615CED", "Q"),
            "doubao" => ("#3370FF", "豆"),
            "siliconflow" => ("#7C3AED", "S"),
            "openrouter" => ("#6366F1", "R"),
            "groq" => ("#F55036", "G"),
            "glm" => ("#2563EB", "Z"),
            "ollama" => ("#52525B", "O"),
            _ => ("#007AFF", ExtractFallbackGlyph(displayName))
        };
    }

    private static string ExtractFallbackGlyph(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return "A";
        }

        return char.ToUpperInvariant(displayName.Trim()[0]).ToString();
    }

    private static IBrush ParseBrush(string colorHex)
    {
        return Color.TryParse(colorHex, out var color)
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Color.Parse("#007AFF"));
    }
}
