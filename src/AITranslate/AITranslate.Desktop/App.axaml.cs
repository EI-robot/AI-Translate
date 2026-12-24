using AITranslate.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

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
            services.Localization.SetLanguage(services.AppState.Config.UiLanguage);
            UI.Services.AppStateService.ApplyTheme(services.AppState.Config.ThemeMode);

            desktop.Exit += (_, _) => services.Dispose();

            if (services.AppState.NeedsOnboarding)
            {
                desktop.MainWindow = CreateOnboardingWindow(desktop, services);
            }
            else
            {
                desktop.MainWindow = CreatePlaceholderMainWindow(services);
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
            var mainWindow = CreatePlaceholderMainWindow(services);
            desktop.MainWindow = mainWindow;
            mainWindow.Show();
            window.Close();
        };

        return window;
    }

    private static Window CreatePlaceholderMainWindow(DesktopServiceContainer services)
    {
        // Task 3 will replace this placeholder with the full Bob-style MainWindow.
        return new Window
        {
            Title = services.Localization.GetString("App.Title"),
            Width = 520,
            Height = 620,
            MinWidth = 420,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new Border
            {
                Padding = new Thickness(24),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = services.Localization.GetString("App.Title"),
                            FontSize = 20,
                            FontWeight = FontWeight.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = services.Localization.GetString("Main.Ready"),
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                }
            }
        };
    }
}
