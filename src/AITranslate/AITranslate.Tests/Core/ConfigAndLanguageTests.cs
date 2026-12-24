using AITranslate.Core.Config;
using AITranslate.Core.Language;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.Core.Prompts;
using AITranslate.LLM.Registry;

namespace AITranslate.Tests.Core;

public sealed class ConfigAndLanguageTests : IDisposable
{
    private readonly string _tempRoot;

    public ConfigAndLanguageTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "aitranslate-tests", Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task JsonConfigStore_CreatesMissingParentDirectories_AndRoundTripsAppConfig()
    {
        var configPath = Path.Combine(_tempRoot, "nested", "dir", "config.json");
        var store = new JsonConfigStore(configPath);

        var original = new AppConfig
        {
            UiLanguage = "en",
            PrimaryLanguage = LanguageCode.ChineseSimplified,
            SecondaryLanguage = LanguageCode.English,
            PrimaryVlmProviderId = "gemini-main",
            TtsMode = TtsMode.LlmApi,
            TtsProviderId = "openai-tts",
            Providers =
            [
                new ProviderConfig
                {
                    Id = "gemini-main",
                    PresetId = "gemini",
                    DisplayName = "Gemini",
                    Protocol = LlmProtocolKind.GeminiNative,
                    BaseUrl = "https://generativelanguage.googleapis.com",
                    ApiKey = "test-key",
                    Model = "gemini-2.5-flash",
                    AvailableModels = ["gemini-2.5-flash", "gemini-2.5-pro"],
                    IsEnabled = true,
                    SortOrder = 1,
                    SupportsVision = true,
                    Temperature = 0.2,
                    SendTemperature = true,
                    ExtraBodyJson = """{"thinkingBudget":0}"""
                }
            ],
            Scenes =
            [
                new ScenePrompt
                {
                    Id = "general",
                    Name = "General Translation",
                    Description = "Default translation scene",
                    IsBuiltIn = true,
                    IsDefault = true,
                    Messages =
                    [
                        new ChatMessageItem("system", "Translate from $source to $target."),
                        new ChatMessageItem("user", "$content")
                    ]
                }
            ],
            Glossary =
            [
                new GlossaryEntry
                {
                    SourceTerm = "Impedance Control",
                    TargetTerm = "阻抗控制",
                    Note = "Robotics control term",
                    IsEnabled = true
                }
            ]
        };

        await store.SaveAsync(original);

        Assert.True(File.Exists(configPath));

        var loaded = await store.LoadAsync();
        Assert.Equal("en", loaded.UiLanguage);
        Assert.Equal("zh-CN", loaded.PrimaryLanguage);
        Assert.Equal("en", loaded.SecondaryLanguage);
        Assert.Equal("gemini-main", loaded.PrimaryVlmProviderId);
        Assert.Equal(TtsMode.LlmApi, loaded.TtsMode);
        Assert.Equal("openai-tts", loaded.TtsProviderId);

        var provider = Assert.Single(loaded.Providers);
        Assert.Equal("gemini-main", provider.Id);
        Assert.Equal(LlmProtocolKind.GeminiNative, provider.Protocol);
        Assert.Equal(["gemini-2.5-flash", "gemini-2.5-pro"], provider.AvailableModels);
        Assert.True(provider.SupportsVision);
        Assert.Equal(0.2, provider.Temperature);
        Assert.Equal("""{"thinkingBudget":0}""", provider.ExtraBodyJson);

        var scene = Assert.Single(loaded.Scenes);
        Assert.Equal("general", scene.Id);
        Assert.Equal(2, scene.Messages.Count);

        var glossary = Assert.Single(loaded.Glossary);
        Assert.Equal("Impedance Control", glossary.SourceTerm);
        Assert.Equal("阻抗控制", glossary.TargetTerm);
    }

    [Fact]
    public async Task JsonConfigStore_RecoversToDefaultFactory_WhenFileIsCorruptOrTruncated()
    {
        var configPath = Path.Combine(_tempRoot, "corrupt", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        await File.WriteAllTextAsync(configPath, """{"UiLanguage": "en", "Providers": [{"Id": "broken""");

        var factoryCalled = false;
        var store = new JsonConfigStore(configPath, () =>
        {
            factoryCalled = true;
            return new AppConfig
            {
                UiLanguage = "zh-CN",
                PrimaryLanguage = "zh-CN",
                SecondaryLanguage = "en"
            };
        });

        var loaded = await store.LoadAsync();

        Assert.True(factoryCalled);
        Assert.Equal("zh-CN", loaded.UiLanguage);
        Assert.Equal("zh-CN", loaded.PrimaryLanguage);
        Assert.Equal("en", loaded.SecondaryLanguage);
        Assert.True(File.Exists($"{configPath}.corrupt.bak"));
    }

    [Fact]
    public async Task JsonConfigStore_CorruptJson_CreatesBackupAndRecoversAllElevenDisabledBuiltInPresets()
    {
        var configPath = Path.Combine(_tempRoot, "corrupt-integration", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        const string corruptContent = """{"UiLanguage": "en", "Providers": [BROKEN_JSON""";
        await File.WriteAllTextAsync(configPath, corruptContent);

        var store = new JsonConfigStore(configPath, () =>
        {
            var config = AppConfig.CreateDefault();
            config.Providers = BuiltInProviderRegistry.CreateDefaultConfigs();
            return config;
        });

        var recovered = await store.LoadAsync();

        var backupPath = $"{configPath}.corrupt.bak";
        Assert.True(File.Exists(backupPath));
        Assert.Equal(corruptContent, await File.ReadAllTextAsync(backupPath));

        Assert.Equal(11, recovered.Providers.Count);
        Assert.All(recovered.Providers, p => Assert.False(p.IsEnabled));
        Assert.Contains(recovered.Providers, p => p.Id == "deepseek");
        Assert.Contains(recovered.Providers, p => p.Id == "gemini");
        Assert.Contains(recovered.Providers, p => p.Id == "claude");
        Assert.Contains(recovered.Providers, p => p.Id == "ollama");
    }

    [Fact]
    public async Task JsonConfigStore_ReturnsDefaultFactory_WhenFileDoesNotExist()
    {
        var configPath = Path.Combine(_tempRoot, "missing", "config.json");
        var store = new JsonConfigStore(configPath, () => new AppConfig { UiLanguage = "en" });

        var loaded = await store.LoadAsync();

        Assert.Equal("en", loaded.UiLanguage);
    }

    [Fact]
    public void LanguageDetector_ResolveTargetLanguage_FlipsPureEnglishToChinese()
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            "Model predictive control stabilizes the dexterous hand.",
            LanguageCode.Auto,
            LanguageCode.Auto,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal("en", detectedSource);
        Assert.Equal("zh-CN", effectiveTarget);
    }

    [Fact]
    public void LanguageDetector_ResolveTargetLanguage_FlipsPureChineseToEnglish()
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            "模型预测控制能够稳定灵巧手的多指抓取。",
            LanguageCode.Auto,
            LanguageCode.Auto,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal("zh-CN", detectedSource);
        Assert.Equal("en", effectiveTarget);
    }

    [Fact]
    public void LanguageDetector_ResolveTargetLanguage_HandlesMixedTechnicalChineseAsDominantCjk()
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            "使用 Impedance Control 控制灵巧手",
            LanguageCode.Auto,
            LanguageCode.Auto,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal("zh-CN", detectedSource);
        Assert.Equal("en", effectiveTarget);
    }

    [Theory]
    [InlineData("阿尔伯特・爱因斯坦")]
    [InlineData("中文゠测试")]
    [InlineData("模型控制ー测试")]
    public void LanguageDetector_ResolveTargetLanguage_IgnoresKatakanaPunctuationInChineseText(string chineseWithPunctuation)
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            chineseWithPunctuation,
            LanguageCode.Auto,
            LanguageCode.Auto,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal("zh-CN", detectedSource);
        Assert.Equal("en", effectiveTarget);
    }

    [Fact]
    public void LanguageDetector_Detect_StillDetectsGenuineJapaneseKatakana()
    {
        Assert.Equal("ja", LanguageDetector.Detect("コンピューター"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    [InlineData("🚀🤖✨ 12345 !!!")]
    public void LanguageDetector_ResolveTargetLanguage_HandlesEmptyWhitespaceAndEmojiWithoutThrowing(string input)
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            input,
            LanguageCode.Auto,
            LanguageCode.Auto,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal(LanguageCode.Auto, detectedSource);
        Assert.Equal(LanguageCode.ChineseSimplified, effectiveTarget);
    }

    [Fact]
    public void LanguageDetector_ResolveTargetLanguage_RespectsExplicitTargetOverride()
    {
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            "Hello world",
            LanguageCode.Auto,
            LanguageCode.Japanese,
            LanguageCode.ChineseSimplified,
            LanguageCode.English);

        Assert.Equal("en", detectedSource);
        Assert.Equal("ja", effectiveTarget);
    }

    [Fact]
    public void PromptRenderer_SubstitutesVariables_AndAppendsOnlyCaseInsensitiveMatchedGlossaryEntries()
    {
        var scene = new ScenePrompt
        {
            Id = "academic",
            Name = "Academic",
            Messages =
            [
                new ChatMessageItem("system", "You are a translator from $source to $target."),
                new ChatMessageItem("user", "Translate:\n$content")
            ]
        };

        var glossary = new List<GlossaryEntry>
        {
            new() { SourceTerm = "impedance control", TargetTerm = "阻抗控制", IsEnabled = true },
            new() { SourceTerm = "Dexterous Hand", TargetTerm = "灵巧手", Note = "Preferred term", IsEnabled = true },
            new() { SourceTerm = "Reinforcement Learning", TargetTerm = "强化学习", IsEnabled = true },
            new() { SourceTerm = "torque", TargetTerm = "力矩", IsEnabled = false }
        };

        var rendered = PromptRenderer.Render(
            scene,
            "en",
            "zh-CN",
            "We apply IMPEDANCE CONTROL to a dexterous hand with torque limits ($source literal).",
            glossary);

        Assert.Equal(2, rendered.Count);
        Assert.Equal("system", rendered[0].Role);
        Assert.Contains("from en to zh-CN", rendered[0].Content);
        Assert.Contains("impedance control => 阻抗控制", rendered[0].Content);
        Assert.Contains("Dexterous Hand => 灵巧手", rendered[0].Content);
        Assert.DoesNotContain("Reinforcement Learning", rendered[0].Content);
        Assert.DoesNotContain("torque", rendered[0].Content);

        Assert.Equal("user", rendered[1].Role);
        Assert.Equal("Translate:\nWe apply IMPEDANCE CONTROL to a dexterous hand with torque limits ($source literal).", rendered[1].Content);
    }

    [Fact]
    public void PlatformInterfaces_ExistInCoreWithoutPlatformDependencies()
    {
        Type[] interfaces =
        [
            typeof(IPlatformHotkeyService),
            typeof(IPlatformSelectionService),
            typeof(IPlatformScreenCaptureService),
            typeof(IPlatformTrayService),
            typeof(IPlatformClipboardService),
            typeof(IPlatformSecureStorage),
            typeof(IPlatformTtsService)
        ];

        Assert.All(interfaces, t => Assert.True(t.IsInterface));
    }
}
