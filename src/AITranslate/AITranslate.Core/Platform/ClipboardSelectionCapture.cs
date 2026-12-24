using System.Diagnostics;

namespace AITranslate.Core.Platform;

public static class ClipboardSelectionCapture
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(350);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(25);

    public static async Task<string?> CaptureAsync(
        IPlatformClipboardService clipboard,
        Func<CancellationToken, Task> triggerCopyAsync,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(triggerCopyAsync);

        var effectiveTimeout = timeout ?? DefaultTimeout;
        var effectivePollInterval = pollInterval ?? DefaultPollInterval;
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            effectiveTimeout = DefaultTimeout;
        }

        if (effectivePollInterval <= TimeSpan.Zero)
        {
            effectivePollInterval = DefaultPollInterval;
        }

        var priorText = await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var sentinel = $"__aitranslate_sel_{Guid.NewGuid():N}__";
        var sentinelWritten = false;

        try
        {
            await clipboard.SetTextAsync(sentinel, cancellationToken).ConfigureAwait(false);
            sentinelWritten = true;

            await triggerCopyAsync(cancellationToken).ConfigureAwait(false);

            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var current = await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
                if (current is not null && !string.Equals(current, sentinel, StringComparison.Ordinal))
                {
                    return string.IsNullOrWhiteSpace(current) ? null : current;
                }

                if (stopwatch.Elapsed >= effectiveTimeout)
                {
                    return null;
                }

                var remaining = effectiveTimeout - stopwatch.Elapsed;
                var delay = remaining < effectivePollInterval ? remaining : effectivePollInterval;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (sentinelWritten)
            {
                try
                {
                    await clipboard.SetTextAsync(priorText ?? string.Empty, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort clipboard restoration; never mask capture result or original exception.
                }
            }
        }
    }
}
