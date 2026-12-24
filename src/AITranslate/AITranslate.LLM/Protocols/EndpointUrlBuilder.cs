namespace AITranslate.LLM.Protocols;

public static class EndpointUrlBuilder
{
    public static string Build(string baseUrl, string defaultPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        var trimmedBase = baseUrl.Trim();
        if (trimmedBase.EndsWith('#'))
        {
            return trimmedBase[..^1];
        }

        var cleanBase = trimmedBase.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(defaultPath))
        {
            return cleanBase;
        }

        var normalizedPath = defaultPath.Trim();
        if (!normalizedPath.StartsWith('/'))
        {
            normalizedPath = "/" + normalizedPath;
        }

        if (cleanBase.EndsWith(normalizedPath, StringComparison.OrdinalIgnoreCase))
        {
            return cleanBase;
        }

        if (TryStripLeadingV1(normalizedPath, out var pathAfterVersion))
        {
            if (!string.IsNullOrEmpty(pathAfterVersion) &&
                cleanBase.EndsWith(pathAfterVersion, StringComparison.OrdinalIgnoreCase))
            {
                return cleanBase;
            }

            if (EndsWithVersionSegment(cleanBase))
            {
                return string.IsNullOrEmpty(pathAfterVersion)
                    ? cleanBase
                    : cleanBase + pathAfterVersion;
            }
        }

        return cleanBase + normalizedPath;
    }

    private static bool TryStripLeadingV1(string normalizedPath, out string remainder)
    {
        if (normalizedPath.Equals("/v1", StringComparison.OrdinalIgnoreCase))
        {
            remainder = string.Empty;
            return true;
        }

        if (normalizedPath.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase))
        {
            remainder = normalizedPath[3..];
            return true;
        }

        remainder = string.Empty;
        return false;
    }

    private static bool EndsWithVersionSegment(string url)
    {
        var lastSlash = url.LastIndexOf('/');
        if (lastSlash < 0 || lastSlash + 2 > url.Length)
        {
            return false;
        }

        var segment = url.AsSpan(lastSlash + 1);
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V'))
        {
            return false;
        }

        for (var i = 1; i < segment.Length; i++)
        {
            if (!char.IsAsciiDigit(segment[i]))
            {
                return false;
            }
        }

        return true;
    }
}
