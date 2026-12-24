using System.ComponentModel;
using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Linux;

public sealed class LinuxSelectionService : IPlatformSelectionService
{
    private static readonly TimeSpan PrimaryReadTimeout = TimeSpan.FromMilliseconds(500);
    private readonly IPlatformClipboardService _clipboard;

    public LinuxSelectionService(IPlatformClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public async Task<string?> CaptureSelectedTextAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var preferWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        (string FileName, string[] Args)[] candidates = preferWayland
            ? [
                ("wl-paste", ["--primary", "--no-newline"]),
                ("xclip", ["-o", "-selection", "primary"]),
                ("xsel", ["-o", "-p"])
              ]
            : [
                ("xclip", ["-o", "-selection", "primary"]),
                ("xsel", ["-o", "-p"]),
                ("wl-paste", ["--primary", "--no-newline"])
              ];

        foreach (var (fileName, args) in candidates)
        {
            var primaryText = await TryReadCommandOutputAsync(fileName, args, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(primaryText))
            {
                return primaryText;
            }
        }

        var clipboardText = await _clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(clipboardText) ? null : clipboardText;
    }

    private static async Task<string?> TryReadCommandOutputAsync(
        string fileName,
        string[] args,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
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
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        if (process is null)
        {
            return null;
        }

        using (process)
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeoutCts.CancelAfter(PrimaryReadTimeout);

            try
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    return null;
                }

                return await stdoutTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                return null;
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
}
