using AITranslate.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AITranslate.Desktop;

public sealed partial class App : Application
{
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;

    public DesktopServiceContainer? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new DesktopServiceContainer();
            Services = services;

            services.InitializeAsync().GetAwaiter().GetResult();
            services.AppState.ApplyPreferences();

            desktop.Exit += (_, _) => services.Dispose();

            if (services.AppState.NeedsOnboarding)
            {
                desktop.MainWindow = CreateOnboardingWindow(desktop, services);
            }
            else
            {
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
            Content = new OnboardingView
            {
                DataContext = viewModel
            }
        };

        viewModel.OnboardingCompleted += (_, _) =>
        {
            var mainWindow = CreateMainWindow(services);
            desktop.MainWindow = mainWindow;
            mainWindow.Show();
            window.Close();
        };

        return window;
    }

    private Window CreateMainWindow(DesktopServiceContainer services)
    {
        var mainViewModel = services.CreateMainWindowViewModel();
        var mainWindow = new MainWindow
        {
            DataContext = mainViewModel
        };

        mainViewModel.OpenSettingsRequested += (_, _) => ShowOrActivateSettingsWindow(services);
        mainViewModel.OpenHistoryRequested += (_, _) => ShowOrActivateHistoryWindow(services, mainViewModel, mainWindow);

        return mainWindow;
    }

    private void ShowOrActivateSettingsWindow(DesktopServiceContainer services)
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }

            _settingsWindow.Activate();
            return;
        }

        var settingsViewModel = services.CreateSettingsWindowViewModel();
        var settingsWindow = new SettingsWindow
        {
            DataContext = settingsViewModel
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
        AITranslate.UI.ViewModels.MainWindowViewModel mainViewModel,
        Window mainWindow)
    {
        if (_historyWindow is not null)
        {
            if (_historyWindow.WindowState == WindowState.Minimized)
            {
                _historyWindow.WindowState = WindowState.Normal;
            }

            _historyWindow.Activate();
            if (_historyWindow.DataContext is AITranslate.UI.ViewModels.HistoryViewModel existingVm)
            {
                _ = existingVm.LoadCommand.ExecuteAsync(null);
            }

            return;
        }

        var historyViewModel = services.CreateHistoryViewModel(record =>
        {
            mainViewModel.RestoreFromHistory(record);
            if (mainWindow.WindowState == WindowState.Minimized)
            {
                mainWindow.WindowState = WindowState.Normal;
            }

            mainWindow.Activate();
        });

        var historyWindow = new HistoryWindow
        {
            DataContext = historyViewModel
        };

        historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow = historyWindow;
        historyWindow.Show();
    }
}
