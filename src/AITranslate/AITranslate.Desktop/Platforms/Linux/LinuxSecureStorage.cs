using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Linux;

public sealed class LinuxSecureStorage : IPlatformSecureStorage
{
    private const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private readonly string _secretsDirectory;
    private readonly string _vaultKeyPath;
    private readonly string _serviceName;
    private readonly SemaphoreSlim _vaultLock = new(1, 1);

    public LinuxSecureStorage(string appDataDirectory, string serviceName = "com.aitranslate.desktop")
    {
        if (string.IsNullOrWhiteSpace(appDataDirectory))
        {
            throw new ArgumentException("App data directory must not be empty.", nameof(appDataDirectory));
        }

        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Service name must not be empty.", nameof(serviceName));
        }

        _secretsDirectory = Path.Combine(appDataDirectory, "secrets");
        _vaultKeyPath = Path.Combine(_secretsDirectory, ".vault.key");
        _serviceName = serviceName;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var (exitCode, stdout) = await RunSecretToolAsync(
            ["lookup", "service", _serviceName, "account", key],
            standardInput: null,
            cancellationToken).ConfigureAwait(false);

        if (exitCode == 0)
        {
            var value = stdout.TrimEnd('\r', '\n');
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return await GetFromFallbackVaultAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var (exitCode, _) = await RunSecretToolAsync(
            ["store", "--label=AI-Translate", "service", _serviceName, "account", key],
            standardInput: value,
            cancellationToken).ConfigureAwait(false);

        if (exitCode == 0)
        {
            TryDeleteFile(GetFallbackSecretPath(key));
            return;
        }

        await SetInFallbackVaultAsync(key, value, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await RunSecretToolAsync(
            ["clear", "service", _serviceName, "account", key],
            standardInput: null,
            cancellationToken).ConfigureAwait(false);

        TryDeleteFile(GetFallbackSecretPath(key));
    }

    private async Task<string?> GetFromFallbackVaultAsync(string key, CancellationToken cancellationToken)
    {
        var path = GetFallbackSecretPath(key);
        if (!File.Exists(path) || !File.Exists(_vaultKeyPath))
        {
            return null;
        }

        try
        {
            var masterKey = await File.ReadAllBytesAsync(_vaultKeyPath, cancellationToken).ConfigureAwait(false);
            var payload = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (masterKey.Length != KeySizeBytes || payload.Length < NonceSizeBytes + TagSizeBytes)
            {
                return null;
            }

            var nonce = payload.AsSpan(0, NonceSizeBytes);
            var tag = payload.AsSpan(NonceSizeBytes, TagSizeBytes);
            var cipher = payload.AsSpan(NonceSizeBytes + TagSizeBytes);
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(masterKey, TagSizeBytes);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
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

    private async Task SetInFallbackVaultAsync(string key, string value, CancellationToken cancellationToken)
    {
        var masterKey = await GetOrCreateMasterKeyAsync(cancellationToken).ConfigureAwait(false);
        var plainBytes = Encoding.UTF8.GetBytes(value);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[TagSizeBytes];

        using (var aes = new AesGcm(masterKey, TagSizeBytes))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var payload = new byte[NonceSizeBytes + TagSizeBytes + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSizeBytes);
        cipher.CopyTo(payload, NonceSizeBytes + TagSizeBytes);

        var targetPath = GetFallbackSecretPath(key);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, payload, cancellationToken).ConfigureAwait(false);
            ApplyOwnerOnlyFileMode(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
            ApplyOwnerOnlyFileMode(targetPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private async Task<byte[]> GetOrCreateMasterKeyAsync(CancellationToken cancellationToken)
    {
        await _vaultLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_secretsDirectory);
            ApplyOwnerOnlyDirectoryMode(_secretsDirectory);

            if (File.Exists(_vaultKeyPath))
            {
                var existing = await File.ReadAllBytesAsync(_vaultKeyPath, cancellationToken).ConfigureAwait(false);
                if (existing.Length == KeySizeBytes)
                {
                    return existing;
                }
            }

            var key = RandomNumberGenerator.GetBytes(KeySizeBytes);
            var tempPath = $"{_vaultKeyPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, key, cancellationToken).ConfigureAwait(false);
                ApplyOwnerOnlyFileMode(tempPath);
                File.Move(tempPath, _vaultKeyPath, overwrite: true);
                ApplyOwnerOnlyFileMode(_vaultKeyPath);
                return key;
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }
        }
        finally
        {
            _vaultLock.Release();
        }
    }

    private string GetFallbackSecretPath(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var fileName = $"{Convert.ToHexString(hash).ToLowerInvariant()}.aesgcm";
        return Path.Combine(_secretsDirectory, fileName);
    }

    private static void ApplyOwnerOnlyFileMode(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static void ApplyOwnerOnlyDirectoryMode(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task<(int ExitCode, string StdOut)> RunSecretToolAsync(
        IReadOnlyList<string> arguments,
        string? standardInput,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("secret-tool")
        {
            UseShellExecute = false,
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return (-1, string.Empty);
            }
        }
        catch (Win32Exception)
        {
            return (-1, string.Empty);
        }

        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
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
