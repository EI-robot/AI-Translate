using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.MacOS;

public sealed class MacOsSelectionService : IPlatformSelectionService
{
    private readonly IPlatformClipboardService _clipboard;

    public MacOsSelectionService(IPlatformClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public Task<string?> CaptureSelectedTextAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return Task.FromResult<string?>(null);
        }

        return ClipboardSelectionCapture.CaptureAsync(
            _clipboard,
            SendCommandCAsync,
            cancellationToken: cancellationToken);
    }

    private static async Task SendCommandCAsync(CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "/usr/bin/osascript",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add("tell application \"System Events\" to keystroke \"c\" using command down");

        using var process = Process.Start(psi);
        if (process is null)
        {
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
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
