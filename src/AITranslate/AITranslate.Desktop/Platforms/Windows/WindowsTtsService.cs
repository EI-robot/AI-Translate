using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Windows;

public sealed class WindowsTtsService : IPlatformTtsService
{
    private const string LanguageEnvVar = "AITRANSLATE_TTS_LANG";

    // Fixed PowerShell script: user text is always passed via UTF-8 StandardInput, never interpolated.
    private const string PowerShellSpeechScript =
        "$ErrorActionPreference = 'Stop'; " +
        "[Console]::InputEncoding = [System.Text.Encoding]::UTF8; " +
        "$text = [Console]::In.ReadToEnd(); " +
        "if ([string]::IsNullOrWhiteSpace($text)) { exit 0 }; " +
        "Add-Type -AssemblyName System.Speech; " +
        "$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer; " +
        "try { " +
        "  $lang = $env:AITRANSLATE_TTS_LANG; " +
        "  if (-not [string]::IsNullOrWhiteSpace($lang)) { " +
        "    $prefix = $lang.Split('-')[0]; " +
        "    $voices = $synth.GetInstalledVoices() | Where-Object { $_.Enabled }; " +
        "    $match = $voices | Where-Object { $_.VoiceInfo.Culture.Name -ieq $lang } | Select-Object -First 1; " +
        "    if (-not $match) { $match = $voices | Where-Object { $_.VoiceInfo.Culture.TwoLetterISOLanguageName -ieq $prefix } | Select-Object -First 1 }; " +
        "    if ($match) { $synth.SelectVoice($match.VoiceInfo.Name) } " +
        "  }; " +
        "  $synth.Speak($text) " +
        "} finally { $synth.Dispose() }";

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

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(PowerShellSpeechScript);

        var sanitizedLang = SanitizeLanguageCode(languageCode);
        if (!string.IsNullOrEmpty(sanitizedLang))
        {
            psi.Environment[LanguageEnvVar] = sanitizedLang;
        }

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
