using System.ComponentModel;
using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Linux;

public sealed class LinuxTtsService : IPlatformTtsService
{
    private readonly object _processLock = new();
    private Process? _activeProcess;

    public async Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        var lang = SanitizeLanguageCode(languageCode);

        var spdArgs = new List<string> { "--wait" };
        if (!string.IsNullOrEmpty(lang))
        {
            spdArgs.Add("-l");
            spdArgs.Add(lang);
        }
        spdArgs.Add("--");
        spdArgs.Add(text);

        if (await TryRunSpeechProcessAsync("spd-say", spdArgs, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var espeakArgs = new List<string>();
        if (!string.IsNullOrEmpty(lang))
        {
            espeakArgs.Add("-v");
            espeakArgs.Add(lang);
        }
        espeakArgs.Add("--");
        espeakArgs.Add(text);

        await TryRunSpeechProcessAsync("espeak-ng", espeakArgs, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Process? process;
        lock (_processLock)
        {
            process = _activeProcess;
            _activeProcess = null;
        }

        if (process is not null)
        {
            TryKill(process);
        }

        return Task.CompletedTask;
    }

    private async Task<bool> TryRunSpeechProcessAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(executable)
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
                return false;
            }
        }
        catch (Win32Exception)
        {
            return false;
        }

        lock (_processLock)
        {
            _activeProcess = process;
        }

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignore stream read cancellation after exit.
            }

            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            lock (_processLock)
            {
                if (ReferenceEquals(_activeProcess, process))
                {
                    _activeProcess = null;
                }
            }
        }
    }

    private static string? SanitizeLanguageCode(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return null;
        }

        var trimmed = languageCode.Trim();
        if (string.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            if (!char.IsLetterOrDigit(ch) && ch != '-')
            {
                return null;
            }
        }

        return trimmed;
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
