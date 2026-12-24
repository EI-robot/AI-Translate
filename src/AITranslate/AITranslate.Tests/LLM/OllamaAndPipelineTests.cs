using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Models;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Protocols;

namespace AITranslate.Tests.LLM;

public sealed class OllamaAndPipelineTests
{
    [Fact]
    public void OllamaAdapter_CanHandle_ReturnsTrueOnlyForOllama()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var adapter = new OllamaAdapter(httpClient);

        Assert.True(adapter.CanHandle(LlmProtocolKind.Ollama));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAICompatible));
        Assert.False(adapter.CanHandle(LlmProtocolKind.OpenAIResponses));
        Assert.False(adapter.CanHandle(LlmProtocolKind.GeminiNative));
        Assert.False(adapter.CanHandle(LlmProtocolKind.ClaudeNative));
    }

    [Fact]
    public async Task OllamaAdapter_ListModelsAsync_ParsesApiTagsSortedAndDeduplicated()
    {
        string? capturedUrl = null;
        HttpMethod? capturedMethod = null;

        var tagsJson = """
            {
              "models": [
                { "name": "qwen2.5:7b", "size": 4683087332 },
                { "name": "deepseek-r1:8b", "size": 4920753328 },
                { "name": "qwen2.5:7b", "size": 4683087332 },
                { "name": "llava:latest", "size": 4733363377 }
              ]
            }
            """;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedMethod = req.Method;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(tagsJson, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OllamaAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Id = "ollama",
            Protocol = LlmProtocolKind.Ollama,
            BaseUrl = "http://localhost:11434",
            Model = "qwen2.5:7b"
        };

        var models = await adapter.ListModelsAsync(provider);

        Assert.Equal(HttpMethod.Get, capturedMethod);
        Assert.Equal("http://localhost:11434/api/tags", capturedUrl);
        Assert.Equal(["deepseek-r1:8b", "llava:latest", "qwen2.5:7b"], models);
    }

    [Fact]
    public async Task OllamaAdapter_StreamChatAsync_ParsesNdjsonThinkTagsAndUsage()
    {
        string? capturedUrl = null;
        string? capturedBody = null;

        var ndjson = string.Join("\n",
        [
            """{"model":"deepseek-r1:8b","message":{"role":"assistant","content":"<thi"},"done":false}""",
            """{"model":"deepseek-r1:8b","message":{"role":"assistant","content":"nk>step 1</thi"},"done":false}""",
            """{"model":"deepseek-r1:8b","message":{"role":"assistant","content":"nk>你好，"},"done":false}""",
            """{"model":"deepseek-r1:8b","message":{"role":"assistant","content":"世界"},"done":false}""",
            """{"model":"deepseek-r1:8b","message":{"role":"assistant","content":""},"done":true,"prompt_eval_count":18,"eval_count":9}"""
        ]);

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ndjson, Encoding.UTF8, "application/x-ndjson")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OllamaAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Id = "ollama",
            Protocol = LlmProtocolKind.Ollama,
            BaseUrl = "http://localhost:11434/",
            Model = "deepseek-r1:8b",
            Temperature = 0.2,
            SendTemperature = true,
            ExtraBodyJson = """{"keep_alive":"5m"}"""
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Translate to Chinese."),
            new("user", "Hello, world")
        };

        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        LlmUsage? usage = null;

        await foreach (var chunk in adapter.StreamChatAsync(provider, messages))
        {
            if (chunk.ContentDelta is not null)
            {
                content.Append(chunk.ContentDelta);
            }

            if (chunk.ReasoningDelta is not null)
            {
                reasoning.Append(chunk.ReasoningDelta);
            }

            if (chunk.Usage is not null)
            {
                usage = chunk.Usage;
            }
        }

        Assert.Equal("http://localhost:11434/api/chat", capturedUrl);
        Assert.NotNull(capturedBody);

        using var reqDoc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("deepseek-r1:8b", reqDoc.RootElement.GetProperty("model").GetString());
        Assert.True(reqDoc.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(0.2, reqDoc.RootElement.GetProperty("options").GetProperty("temperature").GetDouble(), 3);
        Assert.Equal("5m", reqDoc.RootElement.GetProperty("keep_alive").GetString());

        Assert.Equal("你好，世界", content.ToString());
        Assert.Equal("step 1", reasoning.ToString());
        Assert.Equal(new LlmUsage(18, 9, 27), usage);
    }

    [Fact]
    public async Task OllamaAdapter_StreamVisionAsync_SendsBase64ImagesOnLastUserMessage()
    {
        string? capturedBody = null;
        var imageBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var expectedBase64 = Convert.ToBase64String(imageBytes);

        var ndjson = """{"model":"llava","message":{"role":"assistant","content":"OCR result"},"done":true,"prompt_eval_count":10,"eval_count":4}""";

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ndjson, Encoding.UTF8, "application/x-ndjson")
            };
        });

        using var httpClient = new HttpClient(handler);
        var adapter = new OllamaAdapter(httpClient);
        var provider = new ProviderConfig
        {
            Id = "ollama-vlm",
            Protocol = LlmProtocolKind.Ollama,
            BaseUrl = "http://localhost:11434",
            Model = "llava",
            SupportsVision = true
        };

        var messages = new List<ChatMessageItem>
        {
            new("system", "Translate image text."),
            new("user", "What does this say?")
        };

        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in adapter.StreamVisionAsync(provider, imageBytes, "image/png", messages))
        {
            chunks.Add(chunk);
        }

        Assert.NotNull(capturedBody);
        using var reqDoc = JsonDocument.Parse(capturedBody!);
        var userMsg = reqDoc.RootElement.GetProperty("messages")[1];
        var images = userMsg.GetProperty("images");
        Assert.Equal(1, images.GetArrayLength());
        Assert.Equal(expectedBase64, images[0].GetString());
        Assert.Contains(chunks, c => c.ContentDelta == "OCR result");
    }

    [Fact]
    public async Task LlmGateway_TestConnectionAsync_ReturnsSuccessAndErrorResults()
    {
        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.Ollama,
            listModels: (provider, _) =>
            {
                if (provider.ApiKey == "bad-key")
                {
                    throw new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized);
                }

                return Task.FromResult<IReadOnlyList<string>>(["qwen2.5:7b", "llama3.2"]);
            });

        var gateway = new LlmGateway([adapter]);

        var okResult = await gateway.TestConnectionAsync(new ProviderConfig
        {
            Id = "ok",
            Protocol = LlmProtocolKind.Ollama,
            BaseUrl = "http://localhost:11434"
        });

        Assert.True(okResult.Success);
        Assert.Equal(2, okResult.ModelCount);
        Assert.True(okResult.ElapsedMs >= 0);
        Assert.Null(okResult.ErrorMessage);

        var failResult = await gateway.TestConnectionAsync(new ProviderConfig
        {
            Id = "fail",
            Protocol = LlmProtocolKind.Ollama,
            BaseUrl = "http://localhost:11434",
            ApiKey = "bad-key"
        });

        Assert.False(failResult.Success);
        Assert.True(failResult.ElapsedMs >= 0);
        Assert.Contains("Unauthorized", failResult.ErrorMessage);
    }

    [Fact]
    public async Task TranslationPipeline_TranslateAllAsync_RunsEnabledProvidersInParallel_SkipsDisabled_AndKeepsContentPure()
    {
        var activeCount = 0;
        var maxConcurrent = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.OpenAICompatible,
            streamChat: (provider, _, ct) => StreamWithBarrierAsync(provider, ct));

        async IAsyncEnumerable<LlmStreamChunk> StreamWithBarrierAsync(
            ProviderConfig provider,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var current = Interlocked.Increment(ref activeCount);
            UpdateMax(ref maxConcurrent, current);
            if (current >= 2)
            {
                gate.TrySetResult();
            }

            // Wait briefly for both enabled providers to be in-flight simultaneously
            await Task.WhenAny(gate.Task, Task.Delay(TimeSpan.FromSeconds(2), ct));
            ct.ThrowIfCancellationRequested();

            try
            {
                yield return new LlmStreamChunk(ReasoningDelta: $"internal-thought-{provider.Id}");
                yield return new LlmStreamChunk(ContentDelta: $"translated-by-{provider.Id}");
                yield return new LlmStreamChunk(Usage: new LlmUsage(10, 5, 15));
            }
            finally
            {
                Interlocked.Decrement(ref activeCount);
            }
        }

        var config = new AppConfig
        {
            PrimaryLanguage = LanguageCode.ChineseSimplified,
            SecondaryLanguage = LanguageCode.English,
            Providers =
            [
                new ProviderConfig
                {
                    Id = "p2",
                    DisplayName = "Second",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "model-2",
                    IsEnabled = true,
                    SortOrder = 2
                },
                new ProviderConfig
                {
                    Id = "p-disabled",
                    DisplayName = "Disabled",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "model-disabled",
                    IsEnabled = false,
                    SortOrder = 0
                },
                new ProviderConfig
                {
                    Id = "p1",
                    DisplayName = "First",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "model-1",
                    IsEnabled = true,
                    SortOrder = 1
                }
            ]
        };

        var historyStore = new InMemoryHistoryStore();
        var gateway = new LlmGateway([adapter]);
        var pipeline = new TranslationPipeline(gateway, config, historyStore);

        var updates = new ConcurrentQueue<ProviderTranslationUpdate>();
        var batch = await pipeline.TranslateAllAsync(
            new TranslationRequest("Hello world"),
            onUpdate: u => updates.Enqueue(u));

        Assert.Equal(2, maxConcurrent);
        Assert.Equal(LanguageCode.English, batch.DetectedSourceLanguage);
        Assert.Equal(LanguageCode.ChineseSimplified, batch.EffectiveTargetLanguage);
        Assert.Equal(2, batch.Results.Count);

        // Ordered by SortOrder (p1 then p2); p-disabled skipped
        Assert.Equal(["p1", "p2"], batch.Results.Select(r => r.ProviderId).ToArray());

        foreach (var result in batch.Results)
        {
            Assert.Equal(ProviderTranslationStatus.Completed, result.Status);
            Assert.Equal($"translated-by-{result.ProviderId}", result.ContentText);
            Assert.Equal($"internal-thought-{result.ProviderId}", result.ReasoningText);
            Assert.DoesNotContain("internal-thought", result.ContentText);
            Assert.True(result.ElapsedMs >= 0);
            Assert.Equal(new LlmUsage(10, 5, 15), result.Usage);
            Assert.Null(result.ErrorMessage);
        }

        Assert.Contains(updates, u => u.Status == ProviderTranslationStatus.Streaming);
        Assert.Single(historyStore.Records);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task TranslationPipeline_TranslateAllAsync_IsolatesProviderHttpFailure_SiblingCompletesNormally(
        HttpStatusCode failureStatus)
    {
        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.OpenAICompatible,
            streamChat: (provider, _, ct) => StreamWithFailureAsync(provider, ct));

        async IAsyncEnumerable<LlmStreamChunk> StreamWithFailureAsync(
            ProviderConfig provider,
            [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();

            if (provider.Id == "failing-a")
            {
                throw new HttpRequestException(
                    $"Provider failed with HTTP {(int)failureStatus}",
                    inner: null,
                    statusCode: failureStatus);
            }

            yield return new LlmStreamChunk(ContentDelta: "Clean sibling translation");
            yield return new LlmStreamChunk(Usage: new LlmUsage(7, 3, 10));
        }

        var config = new AppConfig
        {
            Providers =
            [
                new ProviderConfig
                {
                    Id = "failing-a",
                    DisplayName = "Provider A",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "bad-model",
                    IsEnabled = true,
                    SortOrder = 1
                },
                new ProviderConfig
                {
                    Id = "healthy-b",
                    DisplayName = "Provider B",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "good-model",
                    IsEnabled = true,
                    SortOrder = 2
                }
            ]
        };

        var pipeline = new TranslationPipeline(new LlmGateway([adapter]), config);
        var batch = await pipeline.TranslateAllAsync(new TranslationRequest("Test fault isolation"));

        Assert.Equal(2, batch.Results.Count);

        var resultA = batch.Results[0];
        var resultB = batch.Results[1];

        Assert.Equal("failing-a", resultA.ProviderId);
        Assert.Equal(ProviderTranslationStatus.Failed, resultA.Status);
        Assert.False(string.IsNullOrWhiteSpace(resultA.ErrorMessage));
        Assert.Contains(((int)failureStatus).ToString(), resultA.ErrorMessage);

        Assert.Equal("healthy-b", resultB.ProviderId);
        Assert.Equal(ProviderTranslationStatus.Completed, resultB.Status);
        Assert.Equal("Clean sibling translation", resultB.ContentText);
        Assert.Null(resultB.ErrorMessage);
    }

    [Fact]
    public async Task TranslationPipeline_TranslateAllAsync_CancellingTokenCleanlyStopsInFlightStreams()
    {
        using var cts = new CancellationTokenSource();
        var streamStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = false;

        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.OpenAICompatible,
            streamChat: (_, _, ct) => SlowStreamAsync(ct));

        async IAsyncEnumerable<LlmStreamChunk> SlowStreamAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            yield return new LlmStreamChunk(ContentDelta: "partial");
            streamStarted.TrySetResult();

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
                throw;
            }

            yield return new LlmStreamChunk(ContentDelta: "should-never-arrive");
        }

        var config = new AppConfig
        {
            Providers =
            [
                new ProviderConfig
                {
                    Id = "slow-1",
                    DisplayName = "Slow Provider",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "slow-model",
                    IsEnabled = true,
                    SortOrder = 1
                }
            ]
        };

        var pipeline = new TranslationPipeline(new LlmGateway([adapter]), config);
        var runTask = pipeline.TranslateAllAsync(
            new TranslationRequest("Cancel me"),
            cancellationToken: cts.Token);

        await streamStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();

        var batch = await runTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(cancellationObserved);
        Assert.Single(batch.Results);
        Assert.Equal(ProviderTranslationStatus.Cancelled, batch.Results[0].Status);
        Assert.DoesNotContain("should-never-arrive", batch.Results[0].ContentText);
    }

    [Fact]
    public async Task TranslationPipeline_TranslateImageAsync_RoutesExclusivelyToPrimaryVlmProviderId()
    {
        var invokedProviderIds = new ConcurrentBag<string>();

        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.OpenAICompatible,
            streamVision: (provider, imageBytes, mimeType, _, ct) => StreamVisionStubAsync(provider, ct));

        async IAsyncEnumerable<LlmStreamChunk> StreamVisionStubAsync(
            ProviderConfig provider,
            [EnumeratorCancellation] CancellationToken ct)
        {
            invokedProviderIds.Add(provider.Id);
            await Task.Yield();
            ct.ThrowIfCancellationRequested();

            yield return new LlmStreamChunk(ReasoningDelta: "checking-image");
            yield return new LlmStreamChunk(ContentDelta: "Image translated text");
            yield return new LlmStreamChunk(Usage: new LlmUsage(100, 12, 112));
        }

        var config = new AppConfig
        {
            PrimaryLanguage = LanguageCode.ChineseSimplified,
            PrimaryVlmProviderId = "vlm-primary",
            Providers =
            [
                new ProviderConfig
                {
                    Id = "other-vision-1",
                    DisplayName = "Other Vision 1",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "gpt-4o",
                    IsEnabled = true,
                    SupportsVision = true,
                    SortOrder = 1
                },
                new ProviderConfig
                {
                    Id = "vlm-primary",
                    DisplayName = "Primary VLM",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "qwen-vl-max",
                    IsEnabled = true,
                    SupportsVision = true,
                    SortOrder = 2
                },
                new ProviderConfig
                {
                    Id = "other-vision-2",
                    DisplayName = "Other Vision 2",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "gemini-2.5-flash",
                    IsEnabled = true,
                    SupportsVision = true,
                    SortOrder = 3
                }
            ]
        };

        var pipeline = new TranslationPipeline(new LlmGateway([adapter]), config);
        var result = await pipeline.TranslateImageAsync(
            imageBytes: [1, 2, 3, 4],
            mimeType: "image/png");

        Assert.Single(invokedProviderIds);
        Assert.Equal("vlm-primary", invokedProviderIds.First());
        Assert.Equal("vlm-primary", result.ProviderId);
        Assert.Equal(ProviderTranslationStatus.Completed, result.Status);
        Assert.Equal("Image translated text", result.ContentText);
        Assert.Equal("checking-image", result.ReasoningText);
        Assert.DoesNotContain("checking-image", result.ContentText);
        Assert.Equal(new LlmUsage(100, 12, 112), result.Usage);
    }

    [Fact]
    public async Task TranslationPipeline_TranslateAllAsync_IsolatesProviderTimeout_SiblingCompletesNormally()
    {
        var adapter = new FakeProtocolAdapter(
            LlmProtocolKind.OpenAICompatible,
            streamChat: (provider, _, ct) => StreamWithTimeoutAsync(provider, ct));

        async IAsyncEnumerable<LlmStreamChunk> StreamWithTimeoutAsync(
            ProviderConfig provider,
            [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();

            if (provider.Id == "timeout-a")
            {
                throw new TaskCanceledException("The request timed out after 30s.");
            }

            yield return new LlmStreamChunk(ContentDelta: "Sibling survived timeout");
        }

        var config = new AppConfig
        {
            Providers =
            [
                new ProviderConfig
                {
                    Id = "timeout-a",
                    DisplayName = "Timeout Provider",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "m-a",
                    IsEnabled = true,
                    SortOrder = 1
                },
                new ProviderConfig
                {
                    Id = "healthy-b",
                    DisplayName = "Healthy Provider",
                    Protocol = LlmProtocolKind.OpenAICompatible,
                    Model = "m-b",
                    IsEnabled = true,
                    SortOrder = 2
                }
            ]
        };

        var pipeline = new TranslationPipeline(new LlmGateway([adapter]), config);
        var batch = await pipeline.TranslateAllAsync(new TranslationRequest("Timeout isolation test"));

        Assert.Equal(2, batch.Results.Count);
        Assert.Equal(ProviderTranslationStatus.Failed, batch.Results[0].Status);
        Assert.Contains("timed out", batch.Results[0].ErrorMessage);
        Assert.Equal(ProviderTranslationStatus.Completed, batch.Results[1].Status);
        Assert.Equal("Sibling survived timeout", batch.Results[1].ContentText);
    }

    [Fact]
    public async Task TranslationPipeline_TranslateImageAsync_ThrowsWhenPrimaryVlmProviderMissing()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var gateway = new LlmGateway(httpClient);
        var pipeline = new TranslationPipeline(gateway, new AppConfig { PrimaryVlmProviderId = null });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.TranslateImageAsync([1, 2, 3], "image/png"));
    }

    [Fact]
    public void LlmGateway_DefaultConstructor_ResolvesAllBuiltInProtocols()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var gateway = new LlmGateway(httpClient);

        Assert.IsType<OpenAICompatibleAdapter>(gateway.ResolveAdapter(LlmProtocolKind.OpenAICompatible));
        Assert.IsType<OpenAICompatibleAdapter>(gateway.ResolveAdapter(LlmProtocolKind.OpenAIResponses));
        Assert.IsType<GeminiNativeAdapter>(gateway.ResolveAdapter(LlmProtocolKind.GeminiNative));
        Assert.IsType<ClaudeNativeAdapter>(gateway.ResolveAdapter(LlmProtocolKind.ClaudeNative));
        Assert.IsType<OllamaAdapter>(gateway.ResolveAdapter(LlmProtocolKind.Ollama));
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        do
        {
            current = Volatile.Read(ref target);
            if (candidate <= current)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref target, candidate, current) != current);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _handler(request, cancellationToken);
    }

    private sealed class FakeProtocolAdapter : ILlmProtocolAdapter
    {
        private readonly LlmProtocolKind _protocol;
        private readonly Func<ProviderConfig, IReadOnlyList<ChatMessageItem>, CancellationToken, IAsyncEnumerable<LlmStreamChunk>>? _streamChat;
        private readonly Func<ProviderConfig, CancellationToken, Task<IReadOnlyList<string>>>? _listModels;
        private readonly Func<ProviderConfig, byte[], string, IReadOnlyList<ChatMessageItem>, CancellationToken, IAsyncEnumerable<LlmStreamChunk>>? _streamVision;

        public FakeProtocolAdapter(
            LlmProtocolKind protocol,
            Func<ProviderConfig, IReadOnlyList<ChatMessageItem>, CancellationToken, IAsyncEnumerable<LlmStreamChunk>>? streamChat = null,
            Func<ProviderConfig, CancellationToken, Task<IReadOnlyList<string>>>? listModels = null,
            Func<ProviderConfig, byte[], string, IReadOnlyList<ChatMessageItem>, CancellationToken, IAsyncEnumerable<LlmStreamChunk>>? streamVision = null)
        {
            _protocol = protocol;
            _streamChat = streamChat;
            _listModels = listModels;
            _streamVision = streamVision;
        }

        public bool CanHandle(LlmProtocolKind protocol) => protocol == _protocol;

        public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            CancellationToken cancellationToken = default) =>
            _streamChat is not null
                ? _streamChat(provider, messages, cancellationToken)
                : throw new NotImplementedException();

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default) =>
            _listModels is not null
                ? _listModels(provider, cancellationToken)
                : Task.FromResult<IReadOnlyList<string>>([]);

        public IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
            ProviderConfig provider,
            byte[] imageBytes,
            string mimeType,
            IReadOnlyList<ChatMessageItem> messages,
            CancellationToken cancellationToken = default) =>
            _streamVision is not null
                ? _streamVision(provider, imageBytes, mimeType, messages, cancellationToken)
                : throw new NotImplementedException();
    }

    private sealed class InMemoryHistoryStore : IHistoryStore
    {
        public List<HistoryRecord> Records { get; } = [];

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<long> AddAsync(HistoryRecord record, CancellationToken cancellationToken = default)
        {
            record.Id = Records.Count + 1;
            Records.Add(record);
            return Task.FromResult(record.Id);
        }

        public Task<IReadOnlyList<HistoryRecord>> SearchAsync(
            string? keyword = null,
            int limit = 50,
            int offset = 0,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryRecord>>(Records);

        public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Records.RemoveAll(r => r.Id == id) > 0);

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Records.Clear();
            return Task.CompletedTask;
        }
    }
}
