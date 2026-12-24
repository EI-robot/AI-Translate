using System.ComponentModel;
using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Linux;

public sealed class LinuxScreenCaptureService : IPlatformScreenCaptureService
{
    private enum ToolOutcome
    {
        NotFound,
        FailedOrCancelled,
        Succeeded
    }

    public async Task<byte[]?> CaptureRegionPngAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var tempFilePath = Path.Combine(
            Path.GetTempPath(),
            $"aitranslate-capture-{Guid.NewGuid():N}.png");

        try
        {
            var isWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
            if (isWayland)
            {
                var (slurpOutcome, geometry) = await TryRunToolAsync("slurp", [], captureStdout: true, cancellationToken)
                    .ConfigureAwait(false);

                if (slurpOutcome == ToolOutcome.FailedOrCancelled)
                {
                    return null;
                }

                if (slurpOutcome == ToolOutcome.Succeeded && !string.IsNullOrWhiteSpace(geometry))
                {
                    var (grimOutcome, _) = await TryRunToolAsync("grim", ["-g", geometry.Trim(), tempFilePath], captureStdout: false, cancellationToken)
                        .ConfigureAwait(false);
                    if (grimOutcome == ToolOutcome.Succeeded)
                    {
                        return await ReadCapturedFileAsync(tempFilePath, cancellationToken).ConfigureAwait(false);
                    }

                    if (grimOutcome == ToolOutcome.FailedOrCancelled)
                    {
                        return null;
                    }
                }
            }

            var (gnomeOutcome, _) = await TryRunToolAsync("gnome-screenshot", ["-a", "-f", tempFilePath], captureStdout: false, cancellationToken)
                .ConfigureAwait(false);
            if (gnomeOutcome == ToolOutcome.Succeeded)
            {
                return await ReadCapturedFileAsync(tempFilePath, cancellationToken).ConfigureAwait(false);
            }

            if (gnomeOutcome == ToolOutcome.FailedOrCancelled)
            {
                return null;
            }

            var (scrotOutcome, _) = await TryRunToolAsync("scrot", ["-s", tempFilePath], captureStdout: false, cancellationToken)
                .ConfigureAwait(false);
            if (scrotOutcome == ToolOutcome.Succeeded)
            {
                return await ReadCapturedFileAsync(tempFilePath, cancellationToken).ConfigureAwait(false);
            }

            return null;
        }
        finally
        {
            TryDeleteFile(tempFilePath);
        }
    }

    private static async Task<byte[]?> ReadCapturedFileAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        return bytes.Length > 0 ? bytes : null;
    }

    private static async Task<(ToolOutcome Outcome, string? Stdout)> TryRunToolAsync(
        string fileName,
        string[] args,
        bool captureStdout,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = captureStdout,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Win32Exception)
        {
            return (ToolOutcome.NotFound, null);
        }
        catch (FileNotFoundException)
        {
            return (ToolOutcome.NotFound, null);
        }

        if (process is null)
        {
            return (ToolOutcome.NotFound, null);
        }

        using (process)
        {
            try
            {
                var stdoutTask = captureStdout
                    ? process.StandardOutput.ReadToEndAsync(cancellationToken)
                    : Task.FromResult(string.Empty);

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);

                return process.ExitCode == 0
                    ? (ToolOutcome.Succeeded, stdout)
                    : (ToolOutcome.FailedOrCancelled, null);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }
        }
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
            // Best-effort cleanup.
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
            // Best-effort temp file cleanup.
        }
    }
}
