using System.ComponentModel;
using System.Diagnostics;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.MacOS;

public sealed class MacOsScreenCaptureService : IPlatformScreenCaptureService
{
    public async Task<byte[]?> CaptureRegionPngAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        var tempFilePath = Path.Combine(
            Path.GetTempPath(),
            $"aitranslate-capture-{Guid.NewGuid():N}.png");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/screencapture",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add("-r");
            psi.ArgumentList.Add(tempFilePath);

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
            {
                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    TryKill(process);
                    throw;
                }

                if (process.ExitCode != 0 || !File.Exists(tempFilePath))
                {
                    return null;
                }
            }

            var bytes = await File.ReadAllBytesAsync(tempFilePath, cancellationToken).ConfigureAwait(false);
            return bytes.Length > 0 ? bytes : null;
        }
        finally
        {
            TryDeleteFile(tempFilePath);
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
