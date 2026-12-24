using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsSecureStorage : IPlatformSecureStorage
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AI-Translate.DPAPI.v1");
    private readonly string _secretsDirectory;

    public WindowsSecureStorage(string appDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(appDataDirectory))
        {
            throw new ArgumentException("App data directory must not be empty.", nameof(appDataDirectory));
        }

        _secretsDirectory = Path.Combine(appDataDirectory, "secrets");
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI secure storage is only supported on Windows.");
        }

        var path = GetSecretFilePath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var encrypted = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (encrypted.Length == 0)
            {
                return null;
            }

            var decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI secure storage is only supported on Windows.");
        }

        Directory.CreateDirectory(_secretsDirectory);

        var plainBytes = Encoding.UTF8.GetBytes(value);
        var encrypted = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);

        var targetPath = GetSecretFilePath(key);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, encrypted, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        TryDeleteFile(GetSecretFilePath(key));
        return Task.CompletedTask;
    }

    private string GetSecretFilePath(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var fileName = $"{Convert.ToHexString(hash).ToLowerInvariant()}.dpapi";
        return Path.Combine(_secretsDirectory, fileName);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
