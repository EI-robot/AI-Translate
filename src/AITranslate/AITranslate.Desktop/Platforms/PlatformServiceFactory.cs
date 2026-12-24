using AITranslate.Core.Platform;
using AITranslate.Desktop.Platforms.Linux;
using AITranslate.Desktop.Platforms.MacOS;
using AITranslate.Desktop.Platforms.Windows;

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
}
