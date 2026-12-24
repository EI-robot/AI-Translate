using AITranslate.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AITranslate.Desktop;

public sealed partial class App : Application
{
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

    private static Window CreateOnboardingWindow(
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

    private static Window CreateMainWindow(DesktopServiceContainer services)
    {
        return new MainWindow
        {
            DataContext = services.CreateMainWindowViewModel()
        };
    }
}
