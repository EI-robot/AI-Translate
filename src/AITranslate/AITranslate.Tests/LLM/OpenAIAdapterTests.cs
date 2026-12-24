using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Protocols;

namespace AITranslate.Tests.LLM;

public sealed class OpenAIAdapterTests
{
    [Theory]
    [InlineData("https://api.deepseek.com", "/v1/chat/completions", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com/", "/v1/chat/completions", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1", "/v1/chat/completions", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://proxy.example/custom/v1/", "/v1/chat/completions", "https://proxy.example/custom/v1/chat/completions")]
    [InlineData("https://proxy.example/exact#", "/v1/chat/completions", "https://proxy.example/exact")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3", "/v1/chat/completions", "https://ark.cn-beijing.volces.com/api/v3/chat/completions")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4/", "/v1/models", "https://open.bigmodel.cn/api/paas/v4/models")]
    [InlineData("https://api.openai.com/v1/chat/completions", "/v1/chat/completions", "https://api.openai.com/v1/chat/completions")]
    public void EndpointUrlBuilder_Build_NormalizesUrlsWithoutDoubleV1(
        string baseUrl,
        string defaultPath,
        string expected)
    {
        var actual = EndpointUrlBuilder.Build(baseUrl, defaultPath);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CanHandle_ReturnsTrueOnlyForOpenAICompatibleAndOpenAIResponses()
    {
        using var httpClient = new HttpClient(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var adapter = new OpenAICompatibleAdapter(httpClient);

        Assert.True(adapter.CanHandle(LlmProtocolKind.OpenAICompatible));
        Assert.True(adapter.CanHandle(LlmProtocolKind.OpenAIResponses));
        Assert.False(adapter.CanHandle(LlmProtocolKind.GeminiNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.ClaudeNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.Ollama));
    }

    [Fact]
    public async Task StreamChatAsync_ChatCompletions_SendsAuthAndOptions_ParsesReasoningThinkTagsAndUsage()
    {
        string? capturedUrl = null;
        AuthenticationHeaderValue? capturedAuth = null;
        string? capturedBody = null;

        var ssePayload = string.Join("\n",
        [
            """data: {"choices":[{"delta":{"reasoning_content":"native-thought "}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"<th"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"ink>tag-thought</thi"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"nk>你好，世界"}}]}""",
            "",
            """data: {"choices":[],"usage":{"prompt_tokens":12,"completion_tokens":8,"total_tokens":20}}""",
            "",
            "data: [DONE]",
            ""
        ]);

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedAuth = req.Headers.Authorization;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAICompatible,
            BaseUrl = "https://api.deepseek.com/v1",
            ApiKey = "sk-test-123",
            Model = "deepseek-reasoner",
            Temperature = 0.2,
            SendTemperature = true,
            ExtraBodyJson = """{"max_tokens":512}"""
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "You are a translator."),
            new("user", "Hello, world")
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

        Assert.Equal("https://api.deepseek.com/v1/chat/completions", capturedUrl);
        Assert.NotNull(capturedAuth);
        Assert.Equal("Bearer", capturedAuth!.Scheme);
        Assert.Equal("sk-test-123", capturedAuth.Parameter);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;
        Assert.Equal("deepseek-reasoner", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal(0.2, root.GetProperty("temperature").GetDouble(), precision: 5);
        Assert.Equal(512, root.GetProperty("max_tokens").GetInt32());

        Assert.Equal("你好，世界", contentBuilder.ToString());
        Assert.Equal("native-thought tag-thought", reasoningBuilder.ToString());
        Assert.Equal(new LlmUsage(12, 8, 20), usage);
    }

    [Fact]
    public async Task StreamChatAsync_ChatCompletions_OmitsTemperatureWhenSendTemperatureIsFalse()
    {
        string? capturedBody = null;

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: [DONE]\n", Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAICompatible,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "sk-test",
            Model = "o4-mini",
            Temperature = 0.7,
            SendTemperature = false
        };

        await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hi")]))
        {
        }

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.False(doc.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task StreamChatAsync_Responses_TargetsResponsesEndpointAndParsesOutputTextDelta()
    {
        string? capturedUrl = null;
        string? capturedBody = null;

        var ssePayload = string.Join("\n",
        [
            "event: response.reasoning_summary_text.delta",
            """data: {"type":"response.reasoning_summary_text.delta","delta":"planning "}""",
            "",
            "event: response.output_text.delta",
            """data: {"type":"response.output_text.delta","delta":"Hello "}""",
            "",
            "event: response.output_text.delta",
            """data: {"type":"response.output_text.delta","delta":"world!"}""",
            "",
            "event: response.completed",
            """data: {"type":"response.completed","response":{"usage":{"input_tokens":15,"output_tokens":5,"total_tokens":20}}}""",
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
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAIResponses,
            BaseUrl = "https://api.openai.com",
            ApiKey = "sk-resp",
            Model = "gpt-4.1-mini"
        };

        var contentBuilder = new StringBuilder();
        var reasoningBuilder = new StringBuilder();
        LlmUsage? usage = null;

        await foreach (var chunk in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Translate")]))
        {
            contentBuilder.Append(chunk.ContentDelta);
            reasoningBuilder.Append(chunk.ReasoningDelta);
            if (chunk.Usage is not null)
            {
                usage = chunk.Usage;
            }
        }

        Assert.Equal("https://api.openai.com/v1/responses", capturedUrl);
        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("gpt-4.1-mini", doc.RootElement.GetProperty("model").GetString());
        Assert.True(doc.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("input").ValueKind);

        Assert.Equal("Hello world!", contentBuilder.ToString());
        Assert.Equal("planning ", reasoningBuilder.ToString());
        Assert.Equal(new LlmUsage(15, 5, 20), usage);
    }

    [Fact]
    public async Task ListModelsAsync_CallsModelsEndpointAndReturnsSortedModelIds()
    {
        string? capturedUrl = null;
        HttpMethod? capturedMethod = null;
        AuthenticationHeaderValue? capturedAuth = null;

        const string responseJson = """
        {
          "object": "list",
          "data": [
            { "id": "gpt-4o" },
            { "id": "deepseek-chat" },
            { "id": "gpt-4o-mini" },
            { "id": "gpt-4o" }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedMethod = req.Method;
            capturedAuth = req.Headers.Authorization;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            BaseUrl = "https://api.openai.com/v1/",
            ApiKey = "sk-models"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal(HttpMethod.Get, capturedMethod);
        Assert.Equal("https://api.openai.com/v1/models", capturedUrl);
        Assert.Equal("Bearer", capturedAuth?.Scheme);
        Assert.Equal("sk-models", capturedAuth?.Parameter);
        Assert.Equal(["deepseek-chat", "gpt-4o", "gpt-4o-mini"], models);
    }

    [Fact]
    public async Task StreamVisionAsync_SendsImageUrlDataUriPayloadAndStreamsResponse()
    {
        string? capturedUrl = null;
        string? capturedBody = null;
        byte[] imageBytes = [0x89, 0x50, 0x4E, 0x47];
        var expectedDataUri = $"data:image/png;base64,{Convert.ToBase64String(imageBytes)}";

        var ssePayload = string.Join("\n",
        [
            """data: {"choices":[{"delta":{"content":"Recognized text"}}]}""",
            "",
            "data: [DONE]",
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
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAICompatible,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "sk-vision",
            Model = "gpt-4o-mini",
            SupportsVision = true
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Extract text from the image."),
            new("user", "Read this screenshot.")
        };

        var output = new StringBuilder();
        await foreach (var chunk in adapter.StreamVisionAsync(provider, imageBytes, "image/png", messages))
        {
            output.Append(chunk.ContentDelta);
        }

        Assert.Equal("https://api.openai.com/v1/chat/completions", capturedUrl);
        Assert.Equal("Recognized text", output.ToString());

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        var msgArray = doc.RootElement.GetProperty("messages");
        Assert.Equal(2, msgArray.GetArrayLength());

        var userContent = msgArray[1].GetProperty("content");
        Assert.Equal(JsonValueKind.Array, userContent.ValueKind);
        Assert.Equal("text", userContent[0].GetProperty("type").GetString());
        Assert.Equal("Read this screenshot.", userContent[0].GetProperty("text").GetString());
        Assert.Equal("image_url", userContent[1].GetProperty("type").GetString());
        Assert.Equal(expectedDataUri, userContent[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task SynthesizeAsync_PostsToAudioSpeechAndReturnsAudioBytes()
    {
        string? capturedUrl = null;
        string? capturedBody = null;
        byte[] expectedAudio = [0x49, 0x44, 0x33, 0x03, 0x00, 0x01];

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(expectedAudio)
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            BaseUrl = "https://api.openai.com",
            ApiKey = "sk-tts",
            Model = "gpt-4o-mini-tts"
        };

        var audio = await adapter.SynthesizeAsync(provider, "Hello world", voice: "nova");

        Assert.Equal("https://api.openai.com/v1/audio/speech", capturedUrl);
        Assert.Equal(expectedAudio, audio);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("gpt-4o-mini-tts", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal("Hello world", doc.RootElement.GetProperty("input").GetString());
        Assert.Equal("nova", doc.RootElement.GetProperty("voice").GetString());
    }

    [Theory]
    [InlineData("https://proxy.example/v1/chat/completions#", "https://proxy.example/v1/models")]
    [InlineData("https://proxy.example/v1/responses#", "https://proxy.example/v1/models")]
    [InlineData("https://proxy.example/api/v3/chat/completions#", "https://proxy.example/api/v3/models")]
    public async Task ListModelsAsync_DerivesSiblingModelsUrl_WhenBaseUrlUsesHashRawOverride(
        string baseUrl,
        string expectedUrl)
    {
        string? capturedUrl = null;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"gpt-4o-mini"}]}""", Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            BaseUrl = baseUrl,
            ApiKey = "sk-hash"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal(expectedUrl, capturedUrl);
        Assert.Equal(["gpt-4o-mini"], models);
    }

    [Fact]
    public async Task SynthesizeAsync_DerivesSiblingAudioSpeechUrl_WhenBaseUrlUsesHashRawOverride()
    {
        string? capturedUrl = null;
        byte[] expectedAudio = [0x01, 0x02, 0x03];

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(expectedAudio)
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            BaseUrl = "https://proxy.example/v1/chat/completions#",
            ApiKey = "sk-tts",
            Model = "gpt-4o-mini-tts"
        };

        var audio = await adapter.SynthesizeAsync(provider, "Hello");

        Assert.Equal("https://proxy.example/v1/audio/speech", capturedUrl);
        Assert.Equal(expectedAudio, audio);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task EnsureSuccessAsync_RedactsQueryStringAndApiKey_OnHttpErrors(HttpStatusCode statusCode)
    {
        const string secretKey = "sk-super-secret-value-98765";
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(
                    $$$"""{"error":{"message":"Rejected credential {{{secretKey}}} on upstream"}}""",
                    Encoding.UTF8,
                    "application/json")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAICompatible,
            BaseUrl = $"https://proxy.example/v1/chat/completions?key={secretKey}&api-version=2024#",
            ApiKey = secretKey,
            Model = "gpt-4o-mini"
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hi")]))
            {
            }
        });

        Assert.Equal(statusCode, ex.StatusCode);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("api-version=2024", ex.Message, StringComparison.Ordinal);
        Assert.Contains("?[REDACTED]", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StreamChatAsync_ChatCompletions_ThrowsInvalidOperationExceptionOnMidStreamError_WithRedaction()
    {
        const string secretKey = "sk-midstream-secret-42";
        var ssePayload = string.Join("\n",
        [
            """data: {"choices":[{"delta":{"content":"Partial "}}]}""",
            "",
            $$$"""data: {"error":{"message":"Quota exceeded for key {{{secretKey}}}","type":"insufficient_quota"}}""",
            ""
        ]);

        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAICompatible,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = secretKey,
            Model = "gpt-4o-mini"
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hi")]))
            {
            }
        });

        Assert.Contains("Quota exceeded", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StreamChatAsync_Responses_ThrowsInvalidOperationExceptionOnResponseFailedEvent_WithRedaction()
    {
        const string secretKey = "sk-resp-secret-77";
        var ssePayload = string.Join("\n",
        [
            "event: response.output_text.delta",
            """data: {"type":"response.output_text.delta","delta":"Partial"}""",
            "",
            "event: response.failed",
            $$$$"""data: {"type":"response.failed","response":{"status":"failed","error":{"code":"server_error","message":"Upstream error with {{{{secretKey}}}}"}}}""",
            ""
        ]);

        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            }));

        using var httpClient = new HttpClient(handler);
        var adapter = new OpenAICompatibleAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Protocol = LlmProtocolKind.OpenAIResponses,
            BaseUrl = "https://api.openai.com",
            ApiKey = secretKey,
            Model = "gpt-4.1-mini"
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in adapter.StreamChatAsync(provider, [new ChatMessageItem("user", "Hi")]))
            {
            }
        });

        Assert.Contains("Upstream error", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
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
