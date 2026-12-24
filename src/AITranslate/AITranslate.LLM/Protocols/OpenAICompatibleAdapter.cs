using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Reasoning;

namespace AITranslate.LLM.Protocols;

public sealed class OpenAICompatibleAdapter : ILlmProtocolAdapter, ILlmTtsAdapter
{
    private const string ChatCompletionsPath = "/v1/chat/completions";
    private const string ResponsesPath = "/v1/responses";
    private const string ModelsPath = "/v1/models";
    private const string AudioSpeechPath = "/v1/audio/speech";
    private const string DefaultTtsModel = "gpt-4o-mini-tts";
    private const string DefaultTtsVoice = "alloy";

    private readonly HttpClient _httpClient;

    public OpenAICompatibleAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public bool CanHandle(LlmProtocolKind protocol) =>
        protocol is LlmProtocolKind.OpenAICompatible or LlmProtocolKind.OpenAIResponses;

    public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);

        return provider.Protocol == LlmProtocolKind.OpenAIResponses
            ? StreamResponsesAsync(provider, BuildResponsesInputArray(messages, dataUri: null), cancellationToken)
            : StreamChatCompletionsAsync(provider, BuildChatMessagesArray(messages, dataUri: null), cancellationToken);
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

        var dataUri = $"data:{mimeType.Trim()};base64,{Convert.ToBase64String(imageBytes)}";

        return provider.Protocol == LlmProtocolKind.OpenAIResponses
            ? StreamResponsesAsync(provider, BuildResponsesInputArray(messages, dataUri), cancellationToken)
            : StreamChatCompletionsAsync(provider, BuildChatMessagesArray(messages, dataUri), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var url = EndpointUrlBuilder.Build(provider.BaseUrl, ModelsPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyAuthorization(request, provider.ApiKey);

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in dataElement.EnumerateArray())
        {
            if (item.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.String)
            {
                var id = idElement.GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }
        }

        var sorted = ids.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    public async Task<byte[]> SynthesizeAsync(
        ProviderConfig provider,
        string text,
        string? voice = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var url = EndpointUrlBuilder.Build(provider.BaseUrl, AudioSpeechPath);
        var payload = new JsonObject
        {
            ["model"] = string.IsNullOrWhiteSpace(provider.Model) ? DefaultTtsModel : provider.Model,
            ["input"] = text,
            ["voice"] = string.IsNullOrWhiteSpace(voice) ? DefaultTtsVoice : voice.Trim()
        };

        MergeExtraBody(payload, provider.ExtraBodyJson);

        using var request = CreateJsonPostRequest(url, provider.ApiKey, payload);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    private async IAsyncEnumerable<LlmStreamChunk> StreamChatCompletionsAsync(
        ProviderConfig provider,
        JsonArray messagesArray,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var url = EndpointUrlBuilder.Build(provider.BaseUrl, ChatCompletionsPath);
        var payload = new JsonObject
        {
            ["model"] = provider.Model,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["messages"] = messagesArray
        };

        if (provider.SendTemperature)
        {
            payload["temperature"] = provider.Temperature;
        }

        MergeExtraBody(payload, provider.ExtraBodyJson);

        using var request = CreateJsonPostRequest(url, provider.ApiKey, payload);
        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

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

            if (!TryExtractSseData(line, out var data))
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            var usage = TryParseChatUsage(root);
            string? explicitReasoning = null;
            string? rawContent = null;

            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var firstChoice = choices[0];
                if (firstChoice.TryGetProperty("delta", out var delta) &&
                    delta.ValueKind == JsonValueKind.Object)
                {
                    explicitReasoning = TryGetString(delta, "reasoning_content")
                        ?? TryGetString(delta, "reasoning");
                    rawContent = TryGetString(delta, "content");
                }
            }

            var (splitContent, splitReasoning) = splitter.Feed(rawContent);
            var combinedReasoning = CombineNonEmpty(explicitReasoning, splitReasoning);
            var contentDelta = string.IsNullOrEmpty(splitContent) ? null : splitContent;

            if (contentDelta is not null || combinedReasoning is not null || usage is not null)
            {
                yield return new LlmStreamChunk(
                    ContentDelta: contentDelta,
                    ReasoningDelta: combinedReasoning,
                    Usage: usage);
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

    private async IAsyncEnumerable<LlmStreamChunk> StreamResponsesAsync(
        ProviderConfig provider,
        JsonArray inputArray,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var url = EndpointUrlBuilder.Build(provider.BaseUrl, ResponsesPath);
        var payload = new JsonObject
        {
            ["model"] = provider.Model,
            ["stream"] = true,
            ["input"] = inputArray
        };

        if (provider.SendTemperature)
        {
            payload["temperature"] = provider.Temperature;
        }

        MergeExtraBody(payload, provider.ExtraBodyJson);

        using var request = CreateJsonPostRequest(url, provider.ApiKey, payload);
        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var splitter = new ReasoningStreamSplitter();
        string? currentEvent = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (line.Length == 0)
            {
                currentEvent = null;
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                currentEvent = line["event:".Length..].Trim();
                continue;
            }

            if (!TryExtractSseData(line, out var data))
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            var eventType = TryGetString(root, "type") ?? currentEvent;

            if (string.Equals(eventType, "response.output_text.delta", StringComparison.Ordinal))
            {
                var rawDelta = TryGetString(root, "delta");
                var (splitContent, splitReasoning) = splitter.Feed(rawDelta);
                if (!string.IsNullOrEmpty(splitContent) || !string.IsNullOrEmpty(splitReasoning))
                {
                    yield return new LlmStreamChunk(
                        ContentDelta: string.IsNullOrEmpty(splitContent) ? null : splitContent,
                        ReasoningDelta: string.IsNullOrEmpty(splitReasoning) ? null : splitReasoning);
                }
            }
            else if (eventType is "response.reasoning_summary_text.delta"
                or "response.reasoning_text.delta"
                or "response.reasoning.delta")
            {
                var reasoningDelta = TryGetString(root, "delta");
                if (!string.IsNullOrEmpty(reasoningDelta))
                {
                    yield return new LlmStreamChunk(ReasoningDelta: reasoningDelta);
                }
            }
            else if (string.Equals(eventType, "response.completed", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("response", out var respElement) &&
                    respElement.ValueKind == JsonValueKind.Object)
                {
                    var usage = TryParseResponsesUsage(respElement);
                    if (usage is not null)
                    {
                        yield return new LlmStreamChunk(Usage: usage);
                    }
                }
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

    private static JsonArray BuildChatMessagesArray(IReadOnlyList<ChatMessageItem> messages, string? dataUri)
    {
        var array = new JsonArray();
        var lastUserIndex = -1;

        if (dataUri is not null)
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
            if (i == lastUserIndex && dataUri is not null)
            {
                var contentParts = new JsonArray();
                if (!string.IsNullOrEmpty(msg.Content))
                {
                    contentParts.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = msg.Content
                    });
                }

                contentParts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = dataUri
                    }
                });

                array.Add(new JsonObject
                {
                    ["role"] = msg.Role,
                    ["content"] = contentParts
                });
            }
            else
            {
                array.Add(new JsonObject
                {
                    ["role"] = msg.Role,
                    ["content"] = msg.Content
                });
            }
        }

        if (dataUri is not null && lastUserIndex < 0)
        {
            array.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = dataUri
                        }
                    }
                }
            });
        }

        return array;
    }

    private static JsonArray BuildResponsesInputArray(IReadOnlyList<ChatMessageItem> messages, string? dataUri)
    {
        var array = new JsonArray();
        var lastUserIndex = -1;

        if (dataUri is not null)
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
            if (i == lastUserIndex && dataUri is not null)
            {
                var contentParts = new JsonArray();
                if (!string.IsNullOrEmpty(msg.Content))
                {
                    contentParts.Add(new JsonObject
                    {
                        ["type"] = "input_text",
                        ["text"] = msg.Content
                    });
                }

                contentParts.Add(new JsonObject
                {
                    ["type"] = "input_image",
                    ["image_url"] = dataUri
                });

                array.Add(new JsonObject
                {
                    ["role"] = msg.Role,
                    ["content"] = contentParts
                });
            }
            else
            {
                array.Add(new JsonObject
                {
                    ["role"] = msg.Role,
                    ["content"] = msg.Content
                });
            }
        }

        if (dataUri is not null && lastUserIndex < 0)
        {
            array.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "input_image",
                        ["image_url"] = dataUri
                    }
                }
            });
        }

        return array;
    }

    private static HttpRequestMessage CreateJsonPostRequest(string url, string apiKey, JsonObject payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        ApplyAuthorization(request, apiKey);
        return request;
    }

    private static void ApplyAuthorization(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
    }

    private static void MergeExtraBody(JsonObject target, string? extraBodyJson)
    {
        if (string.IsNullOrWhiteSpace(extraBodyJson))
        {
            return;
        }

        var parsed = JsonNode.Parse(extraBodyJson);
        if (parsed is not JsonObject extraObj)
        {
            throw new ArgumentException("ExtraBodyJson must be a valid JSON object.", nameof(extraBodyJson));
        }

        MergeJsonObjects(target, extraObj);
    }

    private static void MergeJsonObjects(JsonObject target, JsonObject source)
    {
        foreach (var kvp in source)
        {
            if (kvp.Value is JsonObject sourceChild && target[kvp.Key] is JsonObject targetChild)
            {
                MergeJsonObjects(targetChild, sourceChild);
            }
            else
            {
                target[kvp.Key] = kvp.Value?.DeepClone();
            }
        }
    }

    private static bool TryExtractSseData(string line, out string data)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            data = string.Empty;
            return false;
        }

        data = line["data:".Length..].Trim();
        return data.Length > 0;
    }

    private static LlmUsage? TryParseChatUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var promptTokens = TryGetInt32(usage, "prompt_tokens");
        var completionTokens = TryGetInt32(usage, "completion_tokens");
        var totalTokens = TryGetInt32(usage, "total_tokens");

        if (promptTokens is null && completionTokens is null && totalTokens is null)
        {
            return null;
        }

        var input = promptTokens ?? 0;
        var output = completionTokens ?? 0;
        var total = totalTokens ?? (input + output);
        return new LlmUsage(input, output, total);
    }

    private static LlmUsage? TryParseResponsesUsage(JsonElement responseElement)
    {
        if (!responseElement.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var inputTokens = TryGetInt32(usage, "input_tokens");
        var outputTokens = TryGetInt32(usage, "output_tokens");
        var totalTokens = TryGetInt32(usage, "total_tokens");

        if (inputTokens is null && outputTokens is null && totalTokens is null)
        {
            return null;
        }

        var input = inputTokens ?? 0;
        var output = outputTokens ?? 0;
        var total = totalTokens ?? (input + output);
        return new LlmUsage(input, output, total);
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static int? TryGetInt32(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var prop) &&
               prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetInt32(out var value)
            ? value
            : null;
    }

    private static string? CombineNonEmpty(string? first, string? second)
    {
        var hasFirst = !string.IsNullOrEmpty(first);
        var hasSecond = !string.IsNullOrEmpty(second);

        if (hasFirst && hasSecond)
        {
            return first + second;
        }

        if (hasFirst)
        {
            return first;
        }

        return hasSecond ? second : null;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string url,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var snippet = errorBody.Length > 500 ? errorBody[..500] : errorBody;
        throw new HttpRequestException(
            $"OpenAI-compatible request to '{url}' failed with HTTP {(int)response.StatusCode} ({response.StatusCode}): {snippet}",
            inner: null,
            statusCode: response.StatusCode);
    }
}
