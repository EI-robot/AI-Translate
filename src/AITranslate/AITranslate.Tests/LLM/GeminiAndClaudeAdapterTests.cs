using System.Net;
using System.Text;
using System.Text.Json;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Protocols;

namespace AITranslate.Tests.LLM;

public sealed class GeminiAndClaudeAdapterTests
{
    [Fact]
    public void Gemini_CanHandle_ReturnsTrueOnlyForGeminiNative()
    {
        using var httpClient = new HttpClient(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var adapter = new GeminiNativeAdapter(httpClient);

        Assert.True(adapter.CanHandle(LlmProtocolKind.GeminiNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.ClaudeNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAICompatible));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAIResponses));
        Assert.False(adapter.CanHandle(LlmProtocolKind.Ollama));
    }

    [Fact]
    public async Task Gemini_StreamChatAsync_PostsToStreamGenerateContentWithKey_MapsSystemSeparatesThoughtsAndParsesUsage()
    {
        string? capturedUrl = null;
        string? capturedApiKey = null;
        string? capturedBody = null;

        var ssePayload = string.Join("\n",
        [
            """data: {"candidates":[{"content":{"role":"model","parts":[{"text":"Analyzing grammar...","thought":true}]}}]}""",
            "",
            """data: {"candidates":[{"content":{"role":"model","parts":[{"text":"你好，"}]}}]}""",
            "",
            """data: {"candidates":[{"content":{"role":"model","parts":[{"text":"世界！"}]}}],"usageMetadata":{"promptTokenCount":18,"candidatesTokenCount":9,"totalTokenCount":27}}""",
            ""
        ]);

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedApiKey = req.Headers.TryGetValues("x-goog-api-key", out var values)
                ? values.FirstOrDefault()
                : null;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://generativelanguage.googleapis.com",
            ApiKey = "gemini-key-123",
            Model = "gemini-2.5-flash",
            Temperature = 0.25,
            SendTemperature = true,
            ExtraBodyJson = """{"generationConfig":{"maxOutputTokens":1024}}"""
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "You are a precise translator."),
            new("user", "Hello"),
            new("assistant", "你好"),
            new("user", "Hello, world!")
        };

        var contentBuilder = new StringBuilder();
        var reasoningBuilder = new StringBuilder();
        LlmUsage? usage = null;

        await foreach (var chunk in adapter.StreamChatAsync(provider, messages))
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
                usage = chunk.Usage;
            }
        }

        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            capturedUrl);
        Assert.Equal("gemini-key-123", capturedApiKey);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;

        var sysText = root.GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        Assert.Equal("You are a precise translator.", sysText);

        var contents = root.GetProperty("contents");
        Assert.Equal(3, contents.GetArrayLength());
        Assert.Equal("user", contents[0].GetProperty("role").GetString());
        Assert.Equal("Hello", contents[0].GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.Equal("你好", contents[1].GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("user", contents[2].GetProperty("role").GetString());
        Assert.Equal("Hello, world!", contents[2].GetProperty("parts")[0].GetProperty("text").GetString());

        var genConfig = root.GetProperty("generationConfig");
        Assert.Equal(0.25, genConfig.GetProperty("temperature").GetDouble(), precision: 5);
        Assert.Equal(1024, genConfig.GetProperty("maxOutputTokens").GetInt32());

        Assert.Equal("Analyzing grammar...", reasoningBuilder.ToString());
        Assert.Equal("你好，世界！", contentBuilder.ToString());
        Assert.Equal(new LlmUsage(18, 9, 27), usage);
    }

    [Fact]
    public async Task Gemini_ListModelsAsync_StripsModelsPrefixAndReturnsSortedModels()
    {
        string? capturedUrl = null;
        HttpMethod? capturedMethod = null;
        string? capturedApiKey = null;

        const string responseJson = """
        {
          "models": [
            { "name": "models/gemini-2.5-pro" },
            { "name": "models/gemini-2.0-flash" },
            { "name": "models/gemini-2.5-flash" },
            { "name": "models/gemini-2.5-flash" }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedMethod = req.Method;
            capturedApiKey = req.Headers.TryGetValues("x-goog-api-key", out var values)
                ? values.FirstOrDefault()
                : null;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://generativelanguage.googleapis.com",
            ApiKey = "gemini-models-key"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal(HttpMethod.Get, capturedMethod);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models", capturedUrl);
        Assert.Equal("gemini-models-key", capturedApiKey);
        Assert.Equal(["gemini-2.0-flash", "gemini-2.5-flash", "gemini-2.5-pro"], models);
    }

    [Fact]
    public async Task Gemini_StreamVisionAsync_EncodesImageAsInlineDataAndStreamsResponse()
    {
        string? capturedUrl = null;
        string? capturedBody = null;
        byte[] imageBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D];
        var expectedBase64 = Convert.ToBase64String(imageBytes);

        var ssePayload = """data: {"candidates":[{"content":{"role":"model","parts":[{"text":"OCR result"}]}}]}""" + "\n";

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
            ApiKey = "gemini-vision-key",
            Model = "gemini-2.5-flash",
            SupportsVision = true
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Extract text."),
            new("user", "Read this image.")
        };

        var output = new StringBuilder();
        await foreach (var chunk in adapter.StreamVisionAsync(provider, imageBytes, "image/png", messages))
        {
            output.Append(chunk.ContentDelta);
        }

        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            capturedUrl);
        Assert.Equal("OCR result", output.ToString());

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var parts = doc.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(2, parts.GetArrayLength());
        Assert.Equal("Read this image.", parts[0].GetProperty("text").GetString());

        var inlineData = parts[1].GetProperty("inlineData");
        Assert.Equal("image/png", inlineData.GetProperty("mimeType").GetString());
        Assert.Equal(expectedBase64, inlineData.GetProperty("data").GetString());
    }

    [Fact]
    public void Claude_CanHandle_ReturnsTrueOnlyForClaudeNative()
    {
        using var httpClient = new HttpClient(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var adapter = new ClaudeNativeAdapter(httpClient);

        Assert.True(adapter.CanHandle(LlmProtocolKind.ClaudeNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.GeminiNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAICompatible));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAIResponses));
        Assert.False(adapter.CanHandle(LlmProtocolKind.Ollama));
    }

    [Fact]
    public async Task Claude_StreamChatAsync_PostsToMessagesWithHeaders_MapsSystemParsesThinkingTextAndUsage()
    {
        string? capturedUrl = null;
        string? capturedApiKey = null;
        string? capturedVersion = null;
        string? capturedBody = null;

        var ssePayload = string.Join("\n",
        [
            "event: message_start",
            """data: {"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":24,"output_tokens":1}}}""",
            "",
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Checking idioms... "}}""",
            "",
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"你好，"}}""",
            "",
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Claude！"}}""",
            "",
            "event: message_delta",
            """data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":11}}""",
            "",
            "event: message_stop",
            """data: {"type":"message_stop"}""",
            ""
        ]);

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedApiKey = req.Headers.TryGetValues("x-api-key", out var keyValues)
                ? keyValues.FirstOrDefault()
                : null;
            capturedVersion = req.Headers.TryGetValues("anthropic-version", out var verValues)
                ? verValues.FirstOrDefault()
                : null;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new ClaudeNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.ClaudeNative,
            BaseUrl = "https://api.anthropic.com",
            ApiKey = "sk-ant-test-123",
            Model = "claude-sonnet-4-20250514",
            Temperature = 0.4,
            SendTemperature = true,
            ExtraBodyJson = """{"max_tokens":2048}"""
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Translate naturally into Chinese."),
            new("user", "Hello, Claude!")
        };

        var contentBuilder = new StringBuilder();
        var reasoningBuilder = new StringBuilder();
        LlmUsage? usage = null;

        await foreach (var chunk in adapter.StreamChatAsync(provider, messages))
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
                usage = chunk.Usage;
            }
        }

        Assert.Equal("https://api.anthropic.com/v1/messages", capturedUrl);
        Assert.Equal("sk-ant-test-123", capturedApiKey);
        Assert.Equal("2023-06-01", capturedVersion);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;
        Assert.Equal("claude-sonnet-4-20250514", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal(2048, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.4, root.GetProperty("temperature").GetDouble(), precision: 5);
        Assert.Equal("Translate naturally into Chinese.", root.GetProperty("system").GetString());

        var msgArray = root.GetProperty("messages");
        Assert.Equal(1, msgArray.GetArrayLength());
        Assert.Equal("user", msgArray[0].GetProperty("role").GetString());
        Assert.Equal("Hello, Claude!", msgArray[0].GetProperty("content").GetString());

        Assert.Equal("Checking idioms... ", reasoningBuilder.ToString());
        Assert.Equal("你好，Claude！", contentBuilder.ToString());
        Assert.Equal(new LlmUsage(24, 11, 35), usage);
    }

    [Fact]
    public async Task Claude_ListModelsAsync_CallsModelsEndpointWithHeadersAndReturnsSortedIds()
    {
        string? capturedUrl = null;
        HttpMethod? capturedMethod = null;
        string? capturedApiKey = null;
        string? capturedVersion = null;

        const string responseJson = """
        {
          "data": [
            { "id": "claude-sonnet-4-20250514" },
            { "id": "claude-3-5-haiku-20241022" },
            { "id": "claude-sonnet-4-20250514" }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedMethod = req.Method;
            capturedApiKey = req.Headers.TryGetValues("x-api-key", out var keyValues)
                ? keyValues.FirstOrDefault()
                : null;
            capturedVersion = req.Headers.TryGetValues("anthropic-version", out var verValues)
                ? verValues.FirstOrDefault()
                : null;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new ClaudeNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.ClaudeNative,
            BaseUrl = "https://api.anthropic.com",
            ApiKey = "sk-ant-models"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal(HttpMethod.Get, capturedMethod);
        Assert.Equal("https://api.anthropic.com/v1/models", capturedUrl);
        Assert.Equal("sk-ant-models", capturedApiKey);
        Assert.Equal("2023-06-01", capturedVersion);
        Assert.Equal(["claude-3-5-haiku-20241022", "claude-sonnet-4-20250514"], models);
    }

    [Fact]
    public async Task Claude_StreamVisionAsync_EncodesImageAsBase64SourceBlockAndStreamsResponse()
    {
        string? capturedUrl = null;
        string? capturedBody = null;
        byte[] imageBytes = [0xFF, 0xD8, 0xFF, 0xE0];
        var expectedBase64 = Convert.ToBase64String(imageBytes);

        var ssePayload = string.Join("\n",
        [
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Detected diagram"}}""",
            "",
            "event: message_stop",
            """data: {"type":"message_stop"}""",
            ""
        ]);

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new ClaudeNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.ClaudeNative,
            BaseUrl = "https://api.anthropic.com/v1",
            ApiKey = "sk-ant-vision",
            Model = "claude-sonnet-4-20250514",
            SupportsVision = true
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Describe and transcribe."),
            new("user", "What is in this photo?")
        };

        var output = new StringBuilder();
        await foreach (var chunk in adapter.StreamVisionAsync(provider, imageBytes, "image/jpeg", messages))
        {
            output.Append(chunk.ContentDelta);
        }

        Assert.Equal("https://api.anthropic.com/v1/messages", capturedUrl);
        Assert.Equal("Detected diagram", output.ToString());

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;
        Assert.Equal("Describe and transcribe.", root.GetProperty("system").GetString());

        var content = root.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(JsonValueKind.Array, content.ValueKind);
        Assert.Equal(2, content.GetArrayLength());

        var imageBlock = content[0];
        Assert.Equal("image", imageBlock.GetProperty("type").GetString());
        var source = imageBlock.GetProperty("source");
        Assert.Equal("base64", source.GetProperty("type").GetString());
        Assert.Equal("image/jpeg", source.GetProperty("media_type").GetString());
        Assert.Equal(expectedBase64, source.GetProperty("data").GetString());

        var textBlock = content[1];
        Assert.Equal("text", textBlock.GetProperty("type").GetString());
        Assert.Equal("What is in this photo?", textBlock.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Gemini_ListModelsAsync_DerivesSiblingModelsUrl_WhenBaseUrlUsesHashRawOverride()
    {
        string? capturedUrl = null;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"models":[{"name":"models/gemini-2.5-flash"}]}""", Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://proxy.example/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse#",
            ApiKey = "gemini-key"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal("https://proxy.example/v1beta/models", capturedUrl);
        Assert.Equal(["gemini-2.5-flash"], models);
    }

    [Fact]
    public async Task Gemini_StreamChatAsync_RedactsQueryStringAndApiKey_OnHttp401Error()
    {
        const string secretKey = "AIzaSySecretGeminiKey12345";
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    $$$"""{"error":{"code":401,"message":"API key {{{secretKey}}} is invalid"}}""",
                    Encoding.UTF8,
                    "application/json")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?key={secretKey}&alt=sse#",
            ApiKey = secretKey,
            Model = "gemini-2.5-flash"
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hello")]))
            {
            }
        });

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("alt=sse", ex.Message, StringComparison.Ordinal);
        Assert.Contains("?[REDACTED]", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gemini_StreamChatAsync_ThrowsInvalidOperationExceptionOnMidStreamError()
    {
        const string secretKey = "AIzaSyMidStreamSecret";
        var ssePayload = $$$"""data: {"error":{"code":429,"message":"Rate limit hit for {{{secretKey}}}","status":"RESOURCE_EXHAUSTED"}}""" + "\n";

        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://generativelanguage.googleapis.com",
            ApiKey = secretKey,
            Model = "gemini-2.5-flash"
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hello")]))
            {
            }
        });

        Assert.Contains("Rate limit hit", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gemini_StreamChatAsync_ThrowsInvalidOperationExceptionOnPromptFeedbackBlockReason()
    {
        var ssePayload = """data: {"promptFeedback":{"blockReason":"SAFETY","blockReasonMessage":"Blocked by safety filter"}}""" + "\n";

        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new GeminiNativeAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.GeminiNative,
            BaseUrl = "https://generativelanguage.googleapis.com",
            ApiKey = "gemini-key",
            Model = "gemini-2.5-flash"
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Blocked content")]))
            {
            }
        });

        Assert.Contains("SAFETY", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Blocked by safety filter", ex.Message, StringComparison.Ordinal);
    }

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return responder(request, cancellationToken);
        }
    }
}
