using AITranslate.Core.Config;
using AITranslate.Core.Platform;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class HotkeysSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppStateService _appState;
    private readonly IUiDispatcher _uiDispatcher;
    private bool _disposed;

    public HotkeysSettingsViewModel(
        AppStateService appState,
        IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        var hotkeys = JsonConfigStore.NormalizeHotkeys(_appState.Config.Hotkeys);
        _showHideGesture = hotkeys.ShowHide;
        _selectionTranslateGesture = hotkeys.SelectionTranslate;
        _screenshotTranslateGesture = hotkeys.ScreenshotTranslate;

        _appState.ConfigChanged += OnAppConfigChanged;
    }

    [ObservableProperty]
    private string _showHideGesture;

    [ObservableProperty]
    private string _selectionTranslateGesture;

    [ObservableProperty]
    private string _screenshotTranslateGesture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationMessage);

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    partial void OnShowHideGestureChanged(string value) => ClearFeedback();

    partial void OnSelectionTranslateGestureChanged(string value) => ClearFeedback();

    partial void OnScreenshotTranslateGestureChanged(string value) => ClearFeedback();

    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (!TryValidateAndNormalize(out var normalizedShowHide, out var normalizedSelection, out var normalizedScreenshot, out var error))
        {
            StatusMessage = string.Empty;
            ValidationMessage = error;
            return;
        }

        ValidationMessage = string.Empty;

        ShowHideGesture = normalizedShowHide;
        SelectionTranslateGesture = normalizedSelection;
        ScreenshotTranslateGesture = normalizedScreenshot;

        _appState.Config.Hotkeys = new HotkeyConfig
        {
            ShowHide = normalizedShowHide,
            SelectionTranslate = normalizedSelection,
            ScreenshotTranslate = normalizedScreenshot
        };

        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);

        _uiDispatcher.Post(() =>
        {
            ValidationMessage = string.Empty;
            StatusMessage = "Hotkeys saved.";
        });
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        ShowHideGesture = HotkeyConfig.DefaultShowHide;
        SelectionTranslateGesture = HotkeyConfig.DefaultSelectionTranslate;
        ScreenshotTranslateGesture = HotkeyConfig.DefaultScreenshotTranslate;

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool TryValidateAndNormalize(
        out string showHide,
        out string selectionTranslate,
        out string screenshotTranslate,
        out string error)
    {
        showHide = string.Empty;
        selectionTranslate = string.Empty;
        screenshotTranslate = string.Empty;

        if (!HotkeyParser.TryNormalize(ShowHideGesture, out showHide))
        {
            error = "Invalid Show / Hide hotkey. Use Modifier+Key (e.g. Alt+Space, Ctrl+Shift+A).";
            return false;
        }

        if (!HotkeyParser.TryNormalize(SelectionTranslateGesture, out selectionTranslate))
        {
            error = "Invalid Translate Selection hotkey. Use Modifier+Key (e.g. Alt+D, Ctrl+Shift+D).";
            return false;
        }

        if (!HotkeyParser.TryNormalize(ScreenshotTranslateGesture, out screenshotTranslate))
        {
            error = "Invalid Screenshot OCR hotkey. Use Modifier+Key (e.g. Alt+S, Ctrl+Shift+S).";
            return false;
        }

        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            showHide,
            selectionTranslate,
            screenshotTranslate
        };

        if (distinct.Count < 3)
        {
            error = "Each global hotkey must be unique.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private void ClearFeedback()
    {
        if (!string.IsNullOrEmpty(ValidationMessage))
        {
            ValidationMessage = string.Empty;
        }

        if (!string.IsNullOrEmpty(StatusMessage))
        {
            StatusMessage = string.Empty;
        }
    }

    private void OnAppConfigChanged(object? sender, AppConfig config)
    {
        _uiDispatcher.Post(() =>
        {
            var normalized = JsonConfigStore.NormalizeHotkeys(config.Hotkeys);
            if (!string.Equals(ShowHideGesture, normalized.ShowHide, StringComparison.Ordinal))
            {
                ShowHideGesture = normalized.ShowHide;
            }

            if (!string.Equals(SelectionTranslateGesture, normalized.SelectionTranslate, StringComparison.Ordinal))
            {
                SelectionTranslateGesture = normalized.SelectionTranslate;
            }

            if (!string.Equals(ScreenshotTranslateGesture, normalized.ScreenshotTranslate, StringComparison.Ordinal))
            {
                ScreenshotTranslateGesture = normalized.ScreenshotTranslate;
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appState.ConfigChanged -= OnAppConfigChanged;
    }
}
