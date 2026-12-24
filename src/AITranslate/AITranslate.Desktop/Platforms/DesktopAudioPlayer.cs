using System.ComponentModel;
using System.Diagnostics;
using AITranslate.UI.Services;

namespace AITranslate.Desktop.Platforms;

public sealed class DesktopAudioPlayer : IAudioPlayer
{
    private const string AudioPathEnvVar = "AITRANSLATE_AUDIO_PATH";

    // Fixed PowerShell script using PresentationCore MediaPlayer so MP3 and WAV play natively on Windows
    // without shell-interpolating the temp file path.
    private const string WindowsAudioScript =
        "$ErrorActionPreference = 'Stop'; " +
        "$path = $env:AITRANSLATE_AUDIO_PATH; " +
        "if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path)) { exit 0 }; " +
        "Add-Type -AssemblyName PresentationCore; " +
        "$player = New-Object System.Windows.Media.MediaPlayer; " +
        "try { " +
        "  $uri = New-Object System.Uri($path); " +
        "  $player.Open($uri); " +
        "  $waitMs = 0; " +
        "  while (-not $player.NaturalDuration.HasTimeSpan -and $waitMs -lt 5000) { Start-Sleep -Milliseconds 50; $waitMs += 50 }; " +
        "  $player.Play(); " +
        "  if ($player.NaturalDuration.HasTimeSpan) { " +
        "    $duration = $player.NaturalDuration.TimeSpan; " +
        "    while ($player.Position -lt $duration) { Start-Sleep -Milliseconds 100 } " +
        "  } else { Start-Sleep -Milliseconds 1000 } " +
        "} finally { $player.Stop(); $player.Close() }";

    private readonly object _processLock = new();
    private Process? _activeProcess;

    public async Task PlayAsync(byte[] audioBytes, CancellationToken cancellationToken = default)
    {
        if (audioBytes is null || audioBytes.Length == 0)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        var extension = DetectAudioExtension(audioBytes);
        var tempFilePath = Path.Combine(Path.GetTempPath(), $"aitranslate-tts-{Guid.NewGuid():N}{extension}");

        try
        {
            await File.WriteAllBytesAsync(tempFilePath, audioBytes, cancellationToken).ConfigureAwait(false);

            if (OperatingSystem.IsWindows())
            {
                var psi = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(WindowsAudioScript);
                psi.Environment[AudioPathEnvVar] = tempFilePath;

                await TryRunPlayerProcessAsync(psi, cancellationToken).ConfigureAwait(false);
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = CreatePlayerStartInfo("/usr/bin/afplay", [tempFilePath]);
                await TryRunPlayerProcessAsync(psi, cancellationToken).ConfigureAwait(false);
            }
            else if (OperatingSystem.IsLinux())
            {
                var candidates = new (string FileName, string[] Args)[]
                {
                    ("ffplay", ["-nodisp", "-autoexit", "-loglevel", "quiet", tempFilePath]),
                    ("mpg123", ["-q", tempFilePath]),
                    ("paplay", [tempFilePath]),
                    ("aplay", [tempFilePath])
                };

                foreach (var (fileName, args) in candidates)
                {
                    if (await TryRunPlayerProcessAsync(CreatePlayerStartInfo(fileName, args), cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            TryDeleteFile(tempFilePath);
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

    private async Task<bool> TryRunPlayerProcessAsync(ProcessStartInfo psi, CancellationToken cancellationToken)
    {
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

            return true;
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

    private static ProcessStartInfo CreatePlayerStartInfo(string fileName, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    private static string DetectAudioExtension(byte[] audioBytes)
    {
        if (audioBytes.Length >= 12 &&
            audioBytes[0] == (byte)'R' && audioBytes[1] == (byte)'I' && audioBytes[2] == (byte)'F' && audioBytes[3] == (byte)'F' &&
            audioBytes[8] == (byte)'W' && audioBytes[9] == (byte)'A' && audioBytes[10] == (byte)'V' && audioBytes[11] == (byte)'E')
        {
            return ".wav";
        }

        if (audioBytes.Length >= 4 &&
            audioBytes[0] == (byte)'O' && audioBytes[1] == (byte)'g' && audioBytes[2] == (byte)'g' && audioBytes[3] == (byte)'S')
        {
            return ".ogg";
        }

        if (audioBytes.Length >= 4 &&
            audioBytes[0] == (byte)'f' && audioBytes[1] == (byte)'L' && audioBytes[2] == (byte)'a' && audioBytes[3] == (byte)'C')
        {
            return ".flac";
        }

        return ".mp3";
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
