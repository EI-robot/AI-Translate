using AITranslate.Core.Config;
using AITranslate.Core.Platform;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.Core;

public sealed class HotkeyAndSelectionTests : IDisposable
{
    private readonly string _tempRoot;

    public HotkeyAndSelectionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "aitranslate-hotkey-tests", Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("Alt+Space", HotkeyModifiers.Alt, "Space", "Alt+Space")]
    [InlineData("Alt+D", HotkeyModifiers.Alt, "D", "Alt+D")]
    [InlineData("ctrl + shift + s", HotkeyModifiers.Control | HotkeyModifiers.Shift, "S", "Ctrl+Shift+S")]
    [InlineData("Option+9", HotkeyModifiers.Alt, "9", "Alt+9")]
    [InlineData("Cmd+Shift+F12", HotkeyModifiers.Meta | HotkeyModifiers.Shift, "F12", "Shift+Win+F12")]
    [InlineData("Super+Enter", HotkeyModifiers.Meta, "Enter", "Win+Enter")]
    [InlineData("Control+Tab", HotkeyModifiers.Control, "Tab", "Ctrl+Tab")]
    [InlineData("Win+Esc", HotkeyModifiers.Meta, "Escape", "Win+Escape")]
    public void HotkeyParser_TryParse_AndNormalize_AcceptsValidGestures(
        string input,
        HotkeyModifiers expectedModifiers,
        string expectedKey,
        string expectedNormalized)
    {
        var ok = HotkeyParser.TryParse(input, out var modifiers, out var key);

        Assert.True(ok);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal(expectedKey, key);
        Assert.Equal(expectedNormalized, HotkeyParser.Normalize(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Alt")]
    [InlineData("Ctrl+Shift")]
    [InlineData("A")]
    [InlineData("Space")]
    [InlineData("Alt++D")]
    [InlineData("Alt+")]
    [InlineData("+D")]
    [InlineData("Alt+A+B")]
    [InlineData("Alt+F13")]
    [InlineData("Alt+F0")]
    [InlineData("Alt+UnknownKey")]
    [InlineData("Ctrl+Ctrl+A")]
    public void HotkeyParser_TryParse_RejectsInvalidGestures(string input)
    {
        var ok = HotkeyParser.TryParse(input, out var modifiers, out var key);

        Assert.False(ok);
        Assert.Equal(HotkeyModifiers.None, modifiers);
        Assert.Equal(string.Empty, key);
        Assert.Equal(string.Empty, HotkeyParser.Normalize(input));
    }

    [Fact]
    public async Task JsonConfigStore_NormalizesAndRoundTripsHotkeyConfig()
    {
        var configPath = Path.Combine(_tempRoot, "config.json");
        var store = new JsonConfigStore(configPath);

        var config = AppConfig.CreateDefault();
        Assert.Equal("Alt+Space", config.Hotkeys.ShowHide);
        Assert.Equal("Alt+D", config.Hotkeys.SelectionTranslate);
        Assert.Equal("Alt+S", config.Hotkeys.ScreenshotTranslate);

        config.Hotkeys = new HotkeyConfig
        {
            ShowHide = "ctrl + alt + space",
            SelectionTranslate = "invalid-gesture",
            ScreenshotTranslate = "shift+f5"
        };

        await store.SaveAsync(config);
        var loaded = await store.LoadAsync();

        Assert.Equal("Ctrl+Alt+Space", loaded.Hotkeys.ShowHide);
        Assert.Equal(HotkeyConfig.DefaultSelectionTranslate, loaded.Hotkeys.SelectionTranslate);
        Assert.Equal("Shift+F5", loaded.Hotkeys.ScreenshotTranslate);
    }

    [Fact]
    public async Task ClipboardSelectionCapture_RestoresPriorClipboard_OnSuccess()
    {
        var clipboard = new FakeClipboardService("original clipboard text");

        var captured = await ClipboardSelectionCapture.CaptureAsync(
            clipboard,
            async ct =>
            {
                await Task.Delay(10, ct);
                await clipboard.SetTextAsync("selected robotics text", ct);
            },
            timeout: TimeSpan.FromMilliseconds(200),
            pollInterval: TimeSpan.FromMilliseconds(10));

        Assert.Equal("selected robotics text", captured);
        Assert.Equal("original clipboard text", clipboard.CurrentText);
    }

    [Fact]
    public async Task ClipboardSelectionCapture_CapturesSameTextAsPriorClipboard_AndRestores()
    {
        var clipboard = new FakeClipboardService("same text");

        var captured = await ClipboardSelectionCapture.CaptureAsync(
            clipboard,
            async ct =>
            {
                await Task.Delay(10, ct);
                await clipboard.SetTextAsync("same text", ct);
            },
            timeout: TimeSpan.FromMilliseconds(200),
            pollInterval: TimeSpan.FromMilliseconds(10));

        Assert.Equal("same text", captured);
        Assert.Equal("same text", clipboard.CurrentText);
    }

    [Fact]
    public async Task ClipboardSelectionCapture_RestoresPriorClipboard_OnEmptySelectionTimeout()
    {
        var clipboard = new FakeClipboardService("must survive timeout");

        var captured = await ClipboardSelectionCapture.CaptureAsync(
            clipboard,
            _ => Task.CompletedTask,
            timeout: TimeSpan.FromMilliseconds(60),
            pollInterval: TimeSpan.FromMilliseconds(10));

        Assert.Null(captured);
        Assert.Equal("must survive timeout", clipboard.CurrentText);
    }

    [Fact]
    public async Task ClipboardSelectionCapture_RestoresPriorClipboard_WhenCopyActionThrows()
    {
        var clipboard = new FakeClipboardService("must survive error");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ClipboardSelectionCapture.CaptureAsync(
                clipboard,
                _ => throw new InvalidOperationException("simulated SendInput failure"),
                timeout: TimeSpan.FromMilliseconds(100),
                pollInterval: TimeSpan.FromMilliseconds(10)));

        Assert.Equal("must survive error", clipboard.CurrentText);
    }

    [Fact]
    public async Task HotkeysSettingsViewModel_ValidatesPersistsAndResetsDefaults()
    {
        var configPath = Path.Combine(_tempRoot, "hotkeys-vm", "config.json");
        var store = new JsonConfigStore(configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService();
        var dispatcher = new InlineUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher);

        using var vm = new HotkeysSettingsViewModel(appState, dispatcher);

        Assert.Equal("Alt+Space", vm.ShowHideGesture);
        Assert.Equal("Alt+D", vm.SelectionTranslateGesture);
        Assert.Equal("Alt+S", vm.ScreenshotTranslateGesture);

        // Invalid gesture should fail validation and not persist.
        vm.ShowHideGesture = "OnlyModifier";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.HasValidationError);
        Assert.False(File.Exists(configPath));
        Assert.Equal("Alt+Space", appState.Config.Hotkeys.ShowHide);

        // Duplicate gesture across actions should fail validation.
        vm.ShowHideGesture = "Ctrl+Alt+T";
        vm.SelectionTranslateGesture = "alt+ctrl+t";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.HasValidationError);
        Assert.False(File.Exists(configPath));

        // Valid custom gestures should normalize and persist cleanly.
        vm.ShowHideGesture = "ctrl + alt + space";
        vm.SelectionTranslateGesture = "ctrl + shift + d";
        vm.ScreenshotTranslateGesture = "ctrl + shift + s";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.HasValidationError);
        Assert.Equal("Ctrl+Alt+Space", vm.ShowHideGesture);
        Assert.Equal("Ctrl+Shift+D", vm.SelectionTranslateGesture);
        Assert.Equal("Ctrl+Shift+S", vm.ScreenshotTranslateGesture);

        var reloaded = await store.LoadAsync();
        Assert.Equal("Ctrl+Alt+Space", reloaded.Hotkeys.ShowHide);
        Assert.Equal("Ctrl+Shift+D", reloaded.Hotkeys.SelectionTranslate);
        Assert.Equal("Ctrl+Shift+S", reloaded.Hotkeys.ScreenshotTranslate);

        // Reset defaults should restore defaults and persist.
        await vm.ResetDefaultsCommand.ExecuteAsync(null);

        Assert.False(vm.HasValidationError);
        Assert.Equal("Alt+Space", vm.ShowHideGesture);
        Assert.Equal("Alt+D", vm.SelectionTranslateGesture);
        Assert.Equal("Alt+S", vm.ScreenshotTranslateGesture);

        var afterReset = await store.LoadAsync();
        Assert.Equal("Alt+Space", afterReset.Hotkeys.ShowHide);
        Assert.Equal("Alt+D", afterReset.Hotkeys.SelectionTranslate);
        Assert.Equal("Alt+S", afterReset.Hotkeys.ScreenshotTranslate);
    }

    private sealed class FakeClipboardService : IPlatformClipboardService
    {
        public FakeClipboardService(string? initialText)
        {
            CurrentText = initialText;
        }

        public string? CurrentText { get; private set; }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CurrentText);
        }

        public Task SetTextAsync(string text, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CurrentText = text;
            return Task.CompletedTask;
        }

        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);
    }
}
