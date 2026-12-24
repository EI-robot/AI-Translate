using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.MacOS;

public sealed class MacOsSecureStorage : IPlatformSecureStorage
{
    private const string SecurityExecutablePath = "/usr/bin/security";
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
            stdinContent: null,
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

        var interactiveCommand =
            $"add-generic-password -U -a {EscapeInteractiveArg(key)} -s {EscapeInteractiveArg(_serviceName)} -w {EscapeInteractiveArg(value)}\n";

        var (exitCode, _) = await RunSecurityCommandAsync(
            ["-i"],
            interactiveCommand,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"macOS Keychain 'security -i' add-generic-password exited with code {exitCode}.");
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await RunSecurityCommandAsync(
            ["delete-generic-password", "-s", _serviceName, "-a", key],
            stdinContent: null,
            cancellationToken).ConfigureAwait(false);
    }

    internal static string EscapeInteractiveArg(string value)
    {
        if (value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
        {
            throw new ArgumentException("Keychain interactive argument cannot contain newline or null characters.", nameof(value));
        }

        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

        return $"\"{escaped}\"";
    }

    private static async Task<(int ExitCode, string StdOut)> RunSecurityCommandAsync(
        IReadOnlyList<string> arguments,
        string? stdinContent,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(SecurityExecutablePath)
        {
            UseShellExecute = false,
            RedirectStandardInput = stdinContent is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (stdinContent is not null)
        {
            psi.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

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

        if (stdinContent is not null)
        {
            await process.StandardInput.WriteAsync(stdinContent.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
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
}
