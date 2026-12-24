using System.ComponentModel;
using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.MacOS;

public sealed class MacOsSecureStorage : IPlatformSecureStorage
{
    private readonly string _serviceName;

    public MacOsSecureStorage(string serviceName = "com.aitranslate.desktop")
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Service name must not be empty.", nameof(serviceName));
        }

        _serviceName = serviceName;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var (exitCode, stdout) = await RunSecurityCommandAsync(
            ["find-generic-password", "-s", _serviceName, "-a", key, "-w"],
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            return null;
        }

        return stdout.TrimEnd('\r', '\n');
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var (exitCode, _) = await RunSecurityCommandAsync(
            ["add-generic-password", "-U", "-s", _serviceName, "-a", key, "-w", value],
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"macOS Keychain 'security add-generic-password' exited with code {exitCode}.");
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await RunSecurityCommandAsync(
            ["delete-generic-password", "-s", _serviceName, "-a", key],
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(int ExitCode, string StdOut)> RunSecurityCommandAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("security")
        {
            UseShellExecute = false,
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
}
