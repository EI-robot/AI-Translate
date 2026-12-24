using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Language;
using AITranslate.Core.Models;
using AITranslate.Core.Prompts;
using AITranslate.LLM.Contracts;

namespace AITranslate.LLM;

public enum ProviderTranslationStatus
{
    Pending,
    Streaming,
    Completed,
    Failed,
    Cancelled
}

public sealed record TranslationRequest(
    string SourceText,
    string SourceLanguage = LanguageCode.Auto,
    string TargetLanguage = LanguageCode.Auto,
    string? SceneId = null,
    bool SaveToHistory = true);

public sealed record ProviderTranslationUpdate(
    string ProviderId,
    string ProviderName,
    string Model,
    int SortOrder,
    ProviderTranslationStatus Status,
    string ContentText,
    string ReasoningText,
    string? ContentDelta = null,
    string? ReasoningDelta = null,
    long ElapsedMs = 0,
    LlmUsage? Usage = null,
    string? ErrorMessage = null);

public sealed record TranslationBatchResult(
    string SourceText,
    string DetectedSourceLanguage,
    string EffectiveTargetLanguage,
    string SceneId,
    IReadOnlyList<ProviderTranslationUpdate> Results);

public sealed class TranslationPipeline
{
    private static readonly ScenePrompt FallbackScene = new()
    {
        Id = "default-translate",
        Name = "Default Translation",
        IsBuiltIn = true,
        IsDefault = true,
        Messages =
        [
            new ChatMessageItem(
                "system",
                "You are a professional translator. Translate the user's text from $source to $target. Output only the translation."),
            new ChatMessageItem("user", "$content")
        ]
    };

    private readonly LlmGateway _gateway;
    private readonly Func<AppConfig> _configAccessor;
    private readonly IHistoryStore? _historyStore;

    public TranslationPipeline(
        LlmGateway gateway,
        AppConfig config,
        IHistoryStore? historyStore = null)
        : this(gateway, () => config ?? throw new ArgumentNullException(nameof(config)), historyStore)
    {
    }

    public TranslationPipeline(
        LlmGateway gateway,
        Func<AppConfig> configAccessor,
        IHistoryStore? historyStore = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _configAccessor = configAccessor ?? throw new ArgumentNullException(nameof(configAccessor));
        _historyStore = historyStore;
    }

    public async Task<TranslationBatchResult> TranslateAllAsync(
        TranslationRequest request,
        Action<ProviderTranslationUpdate>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var config = _configAccessor();
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            request.SourceText,
            request.SourceLanguage,
            request.TargetLanguage,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        var scene = ResolveScene(config, request.SceneId);
        var messages = PromptRenderer.Render(
            scene,
            detectedSource,
            effectiveTarget,
            request.SourceText,
            config.Glossary);

        var enabledProviders = config.Providers
            .Where(p => p.IsEnabled)
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (enabledProviders.Count == 0)
        {
            return new TranslationBatchResult(
                SourceText: request.SourceText,
                DetectedSourceLanguage: detectedSource,
                EffectiveTargetLanguage: effectiveTarget,
                SceneId: scene.Id,
                Results: []);
        }

        var callbackLock = new object();
        var tasks = enabledProviders
            .Select(provider => RunProviderStreamAsync(
                provider,
                ct => _gateway.StreamChatAsync(provider, messages, ct),
                onUpdate,
                callbackLock,
                cancellationToken))
            .ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        if (_historyStore is not null &&
            request.SaveToHistory &&
            !cancellationToken.IsCancellationRequested)
        {
            var record = new HistoryRecord
            {
                SourceText = request.SourceText,
                SourceLang = detectedSource,
                TargetLang = effectiveTarget,
                SceneId = scene.Id,
                ResultsJson = JsonSerializer.Serialize(results),
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            await _historyStore.AddAsync(record, cancellationToken).ConfigureAwait(false);
        }

        return new TranslationBatchResult(
            SourceText: request.SourceText,
            DetectedSourceLanguage: detectedSource,
            EffectiveTargetLanguage: effectiveTarget,
            SceneId: scene.Id,
            Results: results);
    }

    public async Task<ProviderTranslationUpdate> TranslateProviderAsync(
        string providerId,
        TranslationRequest request,
        Action<ProviderTranslationUpdate>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(request);

        var config = _configAccessor();
        var provider = config.Providers.FirstOrDefault(
            p => string.Equals(p.Id, providerId, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            throw new InvalidOperationException($"Provider '{providerId}' was not found in configuration.");
        }

        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            request.SourceText,
            request.SourceLanguage,
            request.TargetLanguage,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        var scene = ResolveScene(config, request.SceneId);
        var messages = PromptRenderer.Render(
            scene,
            detectedSource,
            effectiveTarget,
            request.SourceText,
            config.Glossary);

        var callbackLock = new object();
        return await RunProviderStreamAsync(
            provider,
            ct => _gateway.StreamChatAsync(provider, messages, ct),
            onUpdate,
            callbackLock,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProviderTranslationUpdate> TranslateImageAsync(
        byte[] imageBytes,
        string mimeType,
        string? promptText = null,
        string sourceLanguage = LanguageCode.Auto,
        string targetLanguage = LanguageCode.Auto,
        string? sceneId = null,
        Action<ProviderTranslationUpdate>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }

        var config = _configAccessor();
        if (string.IsNullOrWhiteSpace(config.PrimaryVlmProviderId))
        {
            throw new InvalidOperationException("PrimaryVlmProviderId is not configured.");
        }

        var vlmProvider = config.Providers.FirstOrDefault(
            p => string.Equals(p.Id, config.PrimaryVlmProviderId, StringComparison.OrdinalIgnoreCase));

        if (vlmProvider is null)
        {
            throw new InvalidOperationException(
                $"Primary VLM provider '{config.PrimaryVlmProviderId}' was not found in configuration.");
        }

        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            promptText,
            sourceLanguage,
            targetLanguage,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        var messages = BuildVisionMessages(config, sceneId, detectedSource, effectiveTarget, promptText);
        var callbackLock = new object();

        return await RunProviderStreamAsync(
            vlmProvider,
            ct => _gateway.StreamVisionAsync(vlmProvider, imageBytes, mimeType, messages, ct),
            onUpdate,
            callbackLock,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ProviderTranslationUpdate> RunProviderStreamAsync(
        ProviderConfig provider,
        Func<CancellationToken, IAsyncEnumerable<LlmStreamChunk>> streamFactory,
        Action<ProviderTranslationUpdate>? onUpdate,
        object callbackLock,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var contentBuilder = new StringBuilder();
        var reasoningBuilder = new StringBuilder();
        LlmUsage? latestUsage = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            await foreach (var chunk in streamFactory(cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(chunk.ContentDelta))
                {
                    contentBuilder.Append(chunk.ContentDelta);
                }

                if (!string.IsNullOrEmpty(chunk.ReasoningDelta))
                {
                    reasoningBuilder.Append(chunk.ReasoningDelta);
                }

                if (chunk.Usage is not null)
                {
                    latestUsage = chunk.Usage;
                }

                var streamingUpdate = new ProviderTranslationUpdate(
                    ProviderId: provider.Id,
                    ProviderName: provider.DisplayName,
                    Model: provider.Model,
                    SortOrder: provider.SortOrder,
                    Status: ProviderTranslationStatus.Streaming,
                    ContentText: contentBuilder.ToString(),
                    ReasoningText: reasoningBuilder.ToString(),
                    ContentDelta: chunk.ContentDelta,
                    ReasoningDelta: chunk.ReasoningDelta,
                    ElapsedMs: stopwatch.ElapsedMilliseconds,
                    Usage: latestUsage,
                    ErrorMessage: null);

                Notify(onUpdate, callbackLock, streamingUpdate);
            }

            stopwatch.Stop();
            var completedUpdate = new ProviderTranslationUpdate(
                ProviderId: provider.Id,
                ProviderName: provider.DisplayName,
                Model: provider.Model,
                SortOrder: provider.SortOrder,
                Status: ProviderTranslationStatus.Completed,
                ContentText: contentBuilder.ToString(),
                ReasoningText: reasoningBuilder.ToString(),
                ContentDelta: null,
                ReasoningDelta: null,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                Usage: latestUsage,
                ErrorMessage: null);

            Notify(onUpdate, callbackLock, completedUpdate);
            return completedUpdate;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            var cancelledUpdate = new ProviderTranslationUpdate(
                ProviderId: provider.Id,
                ProviderName: provider.DisplayName,
                Model: provider.Model,
                SortOrder: provider.SortOrder,
                Status: ProviderTranslationStatus.Cancelled,
                ContentText: contentBuilder.ToString(),
                ReasoningText: reasoningBuilder.ToString(),
                ContentDelta: null,
                ReasoningDelta: null,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                Usage: latestUsage,
                ErrorMessage: "Translation was cancelled.");

            Notify(onUpdate, callbackLock, cancelledUpdate);
            return cancelledUpdate;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            var failedUpdate = new ProviderTranslationUpdate(
                ProviderId: provider.Id,
                ProviderName: provider.DisplayName,
                Model: provider.Model,
                SortOrder: provider.SortOrder,
                Status: ProviderTranslationStatus.Failed,
                ContentText: contentBuilder.ToString(),
                ReasoningText: reasoningBuilder.ToString(),
                ContentDelta: null,
                ReasoningDelta: null,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                Usage: latestUsage,
                ErrorMessage: ex.Message);

            Notify(onUpdate, callbackLock, failedUpdate);
            return failedUpdate;
        }
    }

    private static void Notify(
        Action<ProviderTranslationUpdate>? onUpdate,
        object callbackLock,
        ProviderTranslationUpdate update)
    {
        if (onUpdate is null)
        {
            return;
        }

        lock (callbackLock)
        {
            onUpdate(update);
        }
    }

    private static ScenePrompt ResolveScene(AppConfig config, string? sceneId)
    {
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            var matched = config.Scenes.FirstOrDefault(
                s => string.Equals(s.Id, sceneId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                return matched;
            }
        }

        return config.Scenes.FirstOrDefault(s => s.IsDefault)
            ?? config.Scenes.FirstOrDefault()
            ?? FallbackScene;
    }

    private static IReadOnlyList<ChatMessageItem> BuildVisionMessages(
        AppConfig config,
        string? sceneId,
        string detectedSource,
        string effectiveTarget,
        string? promptText)
    {
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            var matchedScene = config.Scenes.FirstOrDefault(
                s => string.Equals(s.Id, sceneId, StringComparison.OrdinalIgnoreCase));
            if (matchedScene is not null)
            {
                return PromptRenderer.Render(
                    matchedScene,
                    detectedSource,
                    effectiveTarget,
                    promptText ?? $"Extract and translate the text in this image into {effectiveTarget}.",
                    config.Glossary);
            }
        }

        var userContent = string.IsNullOrWhiteSpace(promptText)
            ? $"Extract all visible text in this image and translate it into {effectiveTarget}."
            : promptText;

        return
        [
            new ChatMessageItem(
                "system",
                $"You are a professional OCR and translation assistant. Extract all visible text from the image and translate it into {effectiveTarget}. Output only the translation."),
            new ChatMessageItem("user", userContent)
        ];
    }
}
