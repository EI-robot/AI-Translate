using AITranslate.Core.Platform;
using AITranslate.Desktop.Platforms.Linux;
using AITranslate.Desktop.Platforms.MacOS;
using AITranslate.Desktop.Platforms.Windows;
using AITranslate.UI.Services;

namespace AITranslate.Desktop.Platforms;

public static class PlatformServiceFactory
{
    public static IPlatformSecureStorage CreateSecureStorage(string appDataDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsSecureStorage(appDataDirectory);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsSecureStorage();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxSecureStorage(appDataDirectory);
        }

        return new InMemoryPlatformSecureStorage();
    }

    public static IPlatformTtsService CreateTtsService()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsTtsService();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsTtsService();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxTtsService();
        }

        return new StubPlatformTtsService();
    }

    public static IAudioPlayer CreateAudioPlayer() => new DesktopAudioPlayer();

    public static IPlatformHotkeyService CreateHotkeyService()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsHotkeyService();
        }

        return new StubPlatformHotkeyService();
    }

    public static IPlatformSelectionService CreateSelectionService(IPlatformClipboardService clipboardService)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);

        if (OperatingSystem.IsWindows())
        {
            return new WindowsSelectionService(clipboardService);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsSelectionService(clipboardService);
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxSelectionService(clipboardService);
        }

        return new StubPlatformSelectionService();
    }

    public static IPlatformScreenCaptureService CreateScreenCaptureService()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsScreenCaptureService();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsScreenCaptureService();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxScreenCaptureService();
        }

        return new StubPlatformScreenCaptureService();
    }
}
