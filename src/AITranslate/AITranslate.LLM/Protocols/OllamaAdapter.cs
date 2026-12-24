using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Reasoning;

namespace AITranslate.LLM.Protocols;

public sealed class OllamaAdapter : ILlmProtocolAdapter
{
    private const string TagsPath = "/api/tags";
    private const string ChatPath = "/api/chat";

    private readonly HttpClient _httpClient;

    public OllamaAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public bool CanHandle(LlmProtocolKind protocol) =>
        protocol == LlmProtocolKind.Ollama;

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var url = EndpointUrlBuilder.BuildSibling(provider.BaseUrl, TagsPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyAuthorization(request, provider.ApiKey);

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await AdapterProtocolHelpers.EnsureSuccessAsync(
            response, "Ollama", url, provider.ApiKey, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("models", out var modelsElement) ||
            modelsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in modelsElement.EnumerateArray())
        {
            var name = AdapterProtocolHelpers.TryGetString(item, "name")
                ?? AdapterProtocolHelpers.TryGetString(item, "model");
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        var sorted = names.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);

        var messagesArray = BuildMessagesArray(messages, base64Image: null);
        return StreamInternalAsync(provider, messagesArray, cancellationToken);
    }

    public IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
        ProviderConfig provider,
        byte[] imageBytes,
        string mimeType,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        ArgumentNullException.ThrowIfNull(messages);

        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }

        var base64Image = Convert.ToBase64String(imageBytes);
        var messagesArray = BuildMessagesArray(messages, base64Image);
        return StreamInternalAsync(provider, messagesArray, cancellationToken);
    }

    private async IAsyncEnumerable<LlmStreamChunk> StreamInternalAsync(
        ProviderConfig provider,
        JsonArray messagesArray,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var url = EndpointUrlBuilder.Build(provider.BaseUrl, ChatPath);
        var payload = new JsonObject
        {
            ["model"] = provider.Model,
            ["stream"] = true,
            ["messages"] = messagesArray
        };

        if (provider.SendTemperature)
        {
            payload["options"] = new JsonObject
            {
                ["temperature"] = provider.Temperature
            };
        }

        AdapterProtocolHelpers.MergeExtraBody(payload, provider.ExtraBodyJson);

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        ApplyAuthorization(request, provider.ApiKey);

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await AdapterProtocolHelpers.EnsureSuccessAsync(
            response, "Ollama", url, provider.ApiKey, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var splitter = new ReasoningStreamSplitter();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            var error = AdapterProtocolHelpers.TryGetString(root, "error");
            if (!string.IsNullOrWhiteSpace(error))
            {
                var safeUrl = AdapterProtocolHelpers.RedactUrl(url, provider.ApiKey);
                var safeError = AdapterProtocolHelpers.RedactSecret(error, provider.ApiKey);
                throw new HttpRequestException($"Ollama error from '{safeUrl}': {safeError}");
            }

            string? explicitReasoning = null;
            string? rawContent = null;

            if (root.TryGetProperty("message", out var messageElement) &&
                messageElement.ValueKind == JsonValueKind.Object)
            {
                explicitReasoning = AdapterProtocolHelpers.TryGetString(messageElement, "thinking");
                rawContent = AdapterProtocolHelpers.TryGetString(messageElement, "content");
            }

            var (splitContent, splitReasoning) = splitter.Feed(rawContent);
            var combinedReasoning = AdapterProtocolHelpers.CombineNonEmpty(explicitReasoning, splitReasoning);
            var contentDelta = string.IsNullOrEmpty(splitContent) ? null : splitContent;
            var usage = TryParseUsage(root);

            if (contentDelta is not null || combinedReasoning is not null || usage is not null)
            {
                yield return new LlmStreamChunk(
                    ContentDelta: contentDelta,
                    ReasoningDelta: combinedReasoning,
                    Usage: usage);
            }

            if (root.TryGetProperty("done", out var doneElement) &&
                doneElement.ValueKind == JsonValueKind.True)
            {
                break;
            }
        }

        var (flushedContent, flushedReasoning) = splitter.Flush();
        if (!string.IsNullOrEmpty(flushedContent) || !string.IsNullOrEmpty(flushedReasoning))
        {
            yield return new LlmStreamChunk(
                ContentDelta: string.IsNullOrEmpty(flushedContent) ? null : flushedContent,
                ReasoningDelta: string.IsNullOrEmpty(flushedReasoning) ? null : flushedReasoning);
        }
    }

    private static JsonArray BuildMessagesArray(IReadOnlyList<ChatMessageItem> messages, string? base64Image)
    {
        var array = new JsonArray();
        var lastUserIndex = -1;

        if (base64Image is not null)
        {
            for (var i = messages.Count - 1; i >= 0; i--)
            {
                if (string.Equals(messages[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    lastUserIndex = i;
                    break;
                }
            }
        }

        for (var i = 0; i < messages.Count; i++)
        {
            var msg = messages[i];
            var obj = new JsonObject
            {
                ["role"] = msg.Role,
                ["content"] = msg.Content
            };

            if (i == lastUserIndex && base64Image is not null)
            {
                obj["images"] = new JsonArray(base64Image);
            }

            array.Add(obj);
        }

        if (base64Image is not null && lastUserIndex < 0)
        {
            array.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = string.Empty,
                ["images"] = new JsonArray(base64Image)
            });
        }

        return array;
    }

    private static void ApplyAuthorization(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
    }

    private static LlmUsage? TryParseUsage(JsonElement root)
    {
        var promptTokens = AdapterProtocolHelpers.TryGetInt32(root, "prompt_eval_count");
        var evalTokens = AdapterProtocolHelpers.TryGetInt32(root, "eval_count");

        if (promptTokens is null && evalTokens is null)
        {
            return null;
        }

        var input = promptTokens ?? 0;
        var output = evalTokens ?? 0;
        return new LlmUsage(input, output, input + output);
    }
}
