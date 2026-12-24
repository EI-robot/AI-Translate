using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.MacOS;

public sealed class MacOsTtsService : IPlatformTtsService
{
    private const string SayBinaryPath = "/usr/bin/say";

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

        // Pass "-f -" via ArgumentList and stream text over UTF-8 stdin to avoid shell interpolation
        // and prevent leading-dash flag injection or OS command-line length limits.
        var psi = new ProcessStartInfo(SayBinaryPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("-");

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return;
            }
        }
        catch (Win32Exception)
        {
            return;
        }

        lock (_processLock)
        {
            _activeProcess = process;
        }

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.StandardInput.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignore stream read cancellation after exit.
            }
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
