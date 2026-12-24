using AITranslate.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AITranslate.Desktop;

public sealed partial class App : Application
{
    private SettingsWindow? _settingsWindow;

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
        mainViewModel.OpenSettingsRequested += (_, _) => ShowOrActivateSettingsWindow(services);

        return new MainWindow
        {
            DataContext = mainViewModel
        };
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

        var settingsWindow = new SettingsWindow
        {
            DataContext = services.CreateSettingsWindowViewModel()
        };

        settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = settingsWindow;
        settingsWindow.Show();
    }
}
