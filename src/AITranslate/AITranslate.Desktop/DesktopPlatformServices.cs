using System.Collections.Concurrent;
using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Platform;
using AITranslate.Desktop.Platforms;
using AITranslate.LLM;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AITranslate.Desktop;

public sealed class DesktopServiceContainer : IDisposable
{
    private readonly HttpClient _httpClient;

    public DesktopServiceContainer(string? appDataDirectory = null)
    {
        AppDataDirectory = string.IsNullOrWhiteSpace(appDataDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AI-Translate")
            : appDataDirectory;

        ConfigFilePath = Path.Combine(AppDataDirectory, "config.json");
        HistoryDatabasePath = Path.Combine(AppDataDirectory, "history.db");

        ConfigStore = new JsonConfigStore(ConfigFilePath, AppStateService.CreateDefaultAppConfig);
        HistoryStore = new SqliteHistoryStore(HistoryDatabasePath);
        Localization = new LocalizationService();
        UiDispatcher = new AvaloniaUiDispatcher();

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        LlmGateway = new LlmGateway(_httpClient);
        SecureStorage = PlatformServiceFactory.CreateSecureStorage(AppDataDirectory);
        AppState = new AppStateService(ConfigStore, Localization, UiDispatcher, secureStorage: SecureStorage);
        TranslationPipeline = new TranslationPipeline(LlmGateway, () => AppState.Config, HistoryStore);

        ClipboardService = new AvaloniaPlatformClipboardService();
        HotkeyService = PlatformServiceFactory.CreateHotkeyService();
        SelectionService = PlatformServiceFactory.CreateSelectionService(ClipboardService);
        ScreenCaptureService = PlatformServiceFactory.CreateScreenCaptureService();
        TrayService = new StubPlatformTrayService();
        TtsService = PlatformServiceFactory.CreateTtsService();
        AudioPlayer = PlatformServiceFactory.CreateAudioPlayer();
        TtsOrchestrator = new TtsOrchestrator(TtsService, LlmGateway, AudioPlayer, AppState);
    }

    public string AppDataDirectory { get; }
    public string ConfigFilePath { get; }
    public string HistoryDatabasePath { get; }

    public JsonConfigStore ConfigStore { get; }
    public SqliteHistoryStore HistoryStore { get; }
    public LocalizationService Localization { get; }
    public IUiDispatcher UiDispatcher { get; }
    public LlmGateway LlmGateway { get; }
    public AppStateService AppState { get; }
    public TranslationPipeline TranslationPipeline { get; }

    public IPlatformHotkeyService HotkeyService { get; }
    public IPlatformSelectionService SelectionService { get; }
    public IPlatformScreenCaptureService ScreenCaptureService { get; }
    public IPlatformTrayService TrayService { get; }
    public IPlatformClipboardService ClipboardService { get; }
    public IPlatformSecureStorage SecureStorage { get; }
    public IPlatformTtsService TtsService { get; }
    public IAudioPlayer AudioPlayer { get; }
    public ITtsOrchestrator TtsOrchestrator { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(AppDataDirectory);
        await HistoryStore.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await AppState.LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    public OnboardingViewModel CreateOnboardingViewModel() =>
        new(AppState, LlmGateway, Localization, UiDispatcher);

    public MainWindowViewModel CreateMainWindowViewModel() =>
        new(AppState, TranslationPipeline, ClipboardService, TtsService, UiDispatcher, TtsOrchestrator);

    public SettingsWindowViewModel CreateSettingsWindowViewModel() =>
        new(AppState, LlmGateway, Localization, UiDispatcher);

    public HistoryViewModel CreateHistoryViewModel(Action<HistoryRecord>? onRestore = null) =>
        new(HistoryStore, UiDispatcher, onRestore, Localization);

    public void Dispose()
    {
        HotkeyService.UnregisterAll();
        if (HotkeyService is IDisposable disposableHotkey)
        {
            disposableHotkey.Dispose();
        }

        TrayService.Hide();
        _ = TtsOrchestrator.StopAsync();
        _httpClient.Dispose();
    }
}

public sealed class StubPlatformHotkeyService : IPlatformHotkeyService
{
    private readonly ConcurrentDictionary<string, (string Gesture, Action Callback)> _registrations = new(StringComparer.Ordinal);

    public bool Register(string id, string gesture, Action callback)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(gesture) || callback is null)
        {
            return false;
        }

        _registrations[id] = (gesture, callback);
        return true;
    }

    public bool Unregister(string id) =>
        !string.IsNullOrWhiteSpace(id) && _registrations.TryRemove(id, out _);

    public void UnregisterAll() => _registrations.Clear();
}

public sealed class StubPlatformSelectionService : IPlatformSelectionService
{
    public Task<string?> CaptureSelectedTextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}

public sealed class StubPlatformScreenCaptureService : IPlatformScreenCaptureService
{
    public Task<byte[]?> CaptureRegionPngAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<byte[]?>(null);
}

public sealed class StubPlatformTrayService : IPlatformTrayService
{
    public event EventHandler? Activated;

    public string CurrentTooltip { get; private set; } = "AI-Translate";

    public bool IsVisible { get; private set; }

    public void Show(string tooltip)
    {
        CurrentTooltip = tooltip;
        IsVisible = true;
    }

    public void Hide()
    {
        IsVisible = false;
    }

    public void UpdateTooltip(string tooltip)
    {
        CurrentTooltip = tooltip;
    }

    public void SimulateActivate() => Activated?.Invoke(this, EventArgs.Empty);
}

public sealed class AvaloniaPlatformClipboardService : IPlatformClipboardService
{
    public async Task<string?> GetTextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var clipboard = TryGetClipboard();
            if (clipboard is null)
            {
                return null;
            }

            return await clipboard.GetTextAsync();
        }).ConfigureAwait(false);
    }

    public async Task SetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var clipboard = TryGetClipboard();
            if (clipboard is null)
            {
                return;
            }

            await clipboard.SetTextAsync(text);
        }).ConfigureAwait(false);
    }

    public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<byte[]?>(null);

    private static Avalonia.Input.Platform.IClipboard? TryGetClipboard()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
            if (window is not null)
            {
                return TopLevel.GetTopLevel(window)?.Clipboard;
            }
        }

        return null;
    }
}

public sealed class InMemoryPlatformSecureStorage : IPlatformSecureStorage
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        _values.TryGetValue(key, out var value);
        return Task.FromResult<string?>(value);
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _values.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

public sealed class StubPlatformTtsService : IPlatformTtsService
{
    public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
