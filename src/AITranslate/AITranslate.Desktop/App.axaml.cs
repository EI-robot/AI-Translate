using AITranslate.Core.Config;
using AITranslate.UI.ViewModels;
using AITranslate.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AITranslate.Desktop;

public sealed partial class App : Application
{
    private const string HotkeyIdShowHide = "show_hide";
    private const string HotkeyIdSelectionTranslate = "selection_translate";
    private const string HotkeyIdScreenshotTranslate = "screenshot_translate";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _mainViewModel;
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;
    private bool _isExiting;
    private int _selectionInFlight;
    private int _screenshotInFlight;
    private IReadOnlyList<string> _lastHotkeyConflicts = [];

    public DesktopServiceContainer? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;

            var services = new DesktopServiceContainer();
            Services = services;

            services.InitializeAsync().GetAwaiter().GetResult();
            services.AppState.ApplyPreferences();
            services.AppState.ConfigChanged += OnAppConfigChanged;
            RegisterConfiguredHotkeys(services, services.AppState.Config);

            desktop.ShutdownRequested += (_, e) =>
            {
                if (!e.Cancel)
                {
                    _isExiting = true;
                }
            };

            desktop.Exit += (_, _) =>
            {
                _isExiting = true;
                services.AppState.ConfigChanged -= OnAppConfigChanged;
                services.Dispose();
            };

            if (services.AppState.NeedsOnboarding)
            {
                desktop.MainWindow = CreateOnboardingWindow(desktop, services);
            }
            else
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                desktop.MainWindow = CreateMainWindow(services);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private Window CreateOnboardingWindow(
        IClassicDesktopStyleApplicationLifetime desktop,
        DesktopServiceContainer services)
    {
        var viewModel = services.CreateOnboardingViewModel();
        var window = new Window
        {
            Title = services.Localization.GetString("Onboarding.Title"),
            Width = 540,
            Height = 560,
            MinWidth = 460,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = TryLoadAppWindowIcon(),
            Content = new OnboardingView
            {
                DataContext = viewModel
            }
        };

        viewModel.OnboardingCompleted += (_, _) =>
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var mainWindow = CreateMainWindow(services);
            desktop.MainWindow = mainWindow;
            mainWindow.Show();
            window.Close();
        };

        return window;
    }

    private MainWindow CreateMainWindow(DesktopServiceContainer services)
    {
        var mainViewModel = services.CreateMainWindowViewModel();
        var mainWindow = new MainWindow
        {
            DataContext = mainViewModel,
            Icon = TryLoadAppWindowIcon()
        };

        _mainViewModel = mainViewModel;
        _mainWindow = mainWindow;

        mainWindow.Closing += (_, e) =>
        {
            if (!_isExiting)
            {
                e.Cancel = true;
                mainWindow.Hide();
            }
        };

        mainViewModel.OpenSettingsRequested += (_, _) => ShowOrActivateSettingsWindow(services);
        mainViewModel.OpenHotkeysSettingsRequested += (_, _) => ShowOrActivateSettingsWindow(services, SettingsTab.Hotkeys);
        mainViewModel.OpenHistoryRequested += (_, _) => ShowOrActivateHistoryWindow(services, mainViewModel, mainWindow);
        mainViewModel.ScreenshotTranslateRequested += (_, _) => _ = TriggerScreenshotTranslateAsync(services);

        if (_lastHotkeyConflicts.Count > 0)
        {
            mainViewModel.ReportHotkeyConflicts(_lastHotkeyConflicts);
        }

        return mainWindow;
    }

    private void OnAppConfigChanged(object? sender, AppConfig config)
    {
        if (Services is not null)
        {
            RegisterConfiguredHotkeys(Services, config);
        }
    }

    private void RegisterConfiguredHotkeys(DesktopServiceContainer services, AppConfig config)
    {
        services.HotkeyService.UnregisterAll();

        var hotkeys = JsonConfigStore.NormalizeHotkeys(config.Hotkeys);
        var isRealHotkeyService = services.HotkeyService is not StubPlatformHotkeyService;
        var failedGestures = new List<string>();

        if (!services.HotkeyService.Register(
                HotkeyIdShowHide,
                hotkeys.ShowHide,
                () => Dispatcher.UIThread.Post(ToggleMainWindowVisibility))
            && isRealHotkeyService)
        {
            failedGestures.Add(hotkeys.ShowHide);
        }

        if (!services.HotkeyService.Register(
                HotkeyIdSelectionTranslate,
                hotkeys.SelectionTranslate,
                () => _ = TriggerSelectionTranslateAsync(services))
            && isRealHotkeyService)
        {
            failedGestures.Add(hotkeys.SelectionTranslate);
        }

        if (!services.HotkeyService.Register(
                HotkeyIdScreenshotTranslate,
                hotkeys.ScreenshotTranslate,
                () => _ = TriggerScreenshotTranslateAsync(services))
            && isRealHotkeyService)
        {
            failedGestures.Add(hotkeys.ScreenshotTranslate);
        }

        _lastHotkeyConflicts = failedGestures;
        _mainViewModel?.ReportHotkeyConflicts(failedGestures);
    }

    private async Task TriggerSelectionTranslateAsync(DesktopServiceContainer services)
    {
        if (Interlocked.Exchange(ref _selectionInFlight, 1) != 0)
        {
            return;
        }

        try
        {
            var selectedText = await services.SelectionService.CaptureSelectedTextAsync().ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                var window = EnsureMainWindow();
                if (window is null)
                {
                    return;
                }

                ShowAndActivateWindow(window);

                if (!string.IsNullOrWhiteSpace(selectedText) && _mainViewModel is not null)
                {
                    _mainViewModel.SourceText = selectedText;
                    _ = _mainViewModel.TranslateCommand.ExecuteAsync(null);
                }
            });
        }
        catch
        {
            // Never crash app on hotkey selection capture errors.
        }
        finally
        {
            Interlocked.Exchange(ref _selectionInFlight, 0);
        }
    }

    private async Task TriggerScreenshotTranslateAsync(DesktopServiceContainer services)
    {
        if (Interlocked.Exchange(ref _screenshotInFlight, 1) != 0)
        {
            return;
        }

        try
        {
            var pngBytes = await services.ScreenCaptureService.CaptureRegionPngAsync().ConfigureAwait(false);
            if (pngBytes is null || pngBytes.Length == 0)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var window = EnsureMainWindow();
                if (window is null)
                {
                    return;
                }

                ShowAndActivateWindow(window);
                if (_mainViewModel is not null)
                {
                    _ = _mainViewModel.TranslateScreenshotAsync(pngBytes);
                }
            });
        }
        catch
        {
            // Never crash app on screenshot capture errors.
        }
        finally
        {
            Interlocked.Exchange(ref _screenshotInFlight, 0);
        }
    }

    private void OnTrayIconClicked(object? sender, EventArgs e) => ToggleMainWindowVisibility();

    private void OnTrayShowHideClick(object? sender, EventArgs e) => ToggleMainWindowVisibility();

    private void OnTrayScreenshotTranslateClick(object? sender, EventArgs e)
    {
        if (Services is not null)
        {
            _ = TriggerScreenshotTranslateAsync(Services);
        }
    }

    private void OnTraySettingsClick(object? sender, EventArgs e)
    {
        if (Services is not null)
        {
            ShowOrActivateSettingsWindow(Services);
        }
    }

    private void OnTrayExitClick(object? sender, EventArgs e)
    {
        _isExiting = true;
        _desktop?.Shutdown();
    }

    private void ToggleMainWindowVisibility()
    {
        var window = _mainWindow ?? _desktop?.MainWindow;
        if (window is null)
        {
            window = EnsureMainWindow();
            if (window is null)
            {
                return;
            }

            ShowAndActivateWindow(window);
            return;
        }

        if (window.IsVisible && window.WindowState != WindowState.Minimized)
        {
            window.Hide();
        }
        else
        {
            ShowAndActivateWindow(window);
        }
    }

    private MainWindow? EnsureMainWindow()
    {
        if (_mainWindow is not null)
        {
            return _mainWindow;
        }

        if (Services is null || _desktop is null)
        {
            return null;
        }

        _desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var mainWindow = CreateMainWindow(Services);
        _desktop.MainWindow = mainWindow;
        return mainWindow;
    }

    private static void ShowAndActivateWindow(Window window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private static WindowIcon? TryLoadAppWindowIcon()
    {
        try
        {
            var uri = new Uri("avares://AITranslate.Desktop/Assets/app-icon.png");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                return new WindowIcon(stream);
            }
        }
        catch
        {
            // Ignore icon load failures in headless/test environments.
        }

        return null;
    }

    private void ShowOrActivateSettingsWindow(DesktopServiceContainer services, SettingsTab? initialTab = null)
    {
        if (_settingsWindow is not null)
        {
            if (initialTab.HasValue && _settingsWindow.DataContext is SettingsWindowViewModel existingVm)
            {
                existingVm.SelectedTab = initialTab.Value;
            }

            ShowAndActivateWindow(_settingsWindow);
            return;
        }

        var settingsViewModel = services.CreateSettingsWindowViewModel();
        if (initialTab.HasValue)
        {
            settingsViewModel.SelectedTab = initialTab.Value;
        }

        var settingsWindow = new SettingsWindow
        {
            DataContext = settingsViewModel,
            Icon = TryLoadAppWindowIcon()
        };

        settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            settingsViewModel.Dispose();
        };
        _settingsWindow = settingsWindow;
        settingsWindow.Show();
    }

    private void ShowOrActivateHistoryWindow(
        DesktopServiceContainer services,
        MainWindowViewModel mainViewModel,
        Window mainWindow)
    {
        if (_historyWindow is not null)
        {
            ShowAndActivateWindow(_historyWindow);
            if (_historyWindow.DataContext is HistoryViewModel existingVm)
            {
                _ = existingVm.LoadCommand.ExecuteAsync(null);
            }

            return;
        }

        var historyViewModel = services.CreateHistoryViewModel(record =>
        {
            mainViewModel.RestoreFromHistory(record);
            ShowAndActivateWindow(mainWindow);
        });

        var historyWindow = new HistoryWindow
        {
            DataContext = historyViewModel,
            Icon = TryLoadAppWindowIcon()
        };

        historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow = historyWindow;
        historyWindow.Show();
    }
}
