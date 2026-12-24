using System.Text.Json;
using System.Text.Json.Nodes;

namespace AITranslate.LLM.Protocols;

internal static class AdapterProtocolHelpers
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const int MaxErrorSnippetLength = 500;

    public static void MergeExtraBody(JsonObject target, string? extraBodyJson)
    {
        if (string.IsNullOrWhiteSpace(extraBodyJson))
        {
            return;
        }

        var parsed = JsonNode.Parse(extraBodyJson);
        if (parsed is not JsonObject extraObj)
        {
            throw new ArgumentException("ExtraBodyJson must be a valid JSON object.", nameof(extraBodyJson));
        }

        MergeJsonObjects(target, extraObj);
    }

    public static void MergeJsonObjects(JsonObject target, JsonObject source)
    {
        foreach (var kvp in source)
        {
            if (kvp.Value is JsonObject sourceChild && target[kvp.Key] is JsonObject targetChild)
            {
                MergeJsonObjects(targetChild, sourceChild);
            }
            else
            {
                target[kvp.Key] = kvp.Value?.DeepClone();
            }
        }
    }

    public static bool TryExtractSseData(string line, out string data)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            data = string.Empty;
            return false;
        }

        data = line["data:".Length..].Trim();
        return data.Length > 0;
    }

    public static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    public static int? TryGetInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out var value)
            ? value
            : null;

    public static string? CombineNonEmpty(string? first, string? second)
    {
        var hasFirst = !string.IsNullOrEmpty(first);
        var hasSecond = !string.IsNullOrEmpty(second);

        if (hasFirst && hasSecond)
        {
            return first + second;
        }

        if (hasFirst)
        {
            return first;
        }

        return hasSecond ? second : null;
    }

    public static bool TryExtractErrorMessage(JsonElement root, out string message)
    {
        if (!root.TryGetProperty("error", out var errorElement) ||
            errorElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            message = string.Empty;
            return false;
        }

        if (errorElement.ValueKind == JsonValueKind.String)
        {
            var text = errorElement.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                message = text;
                return true;
            }

            message = string.Empty;
            return false;
        }

        if (errorElement.ValueKind == JsonValueKind.Object)
        {
            var msg = TryGetString(errorElement, "message");
            if (!string.IsNullOrWhiteSpace(msg))
            {
                message = msg;
                return true;
            }

            var raw = errorElement.GetRawText();
            message = string.IsNullOrWhiteSpace(raw) ? "Unknown error." : raw;
            return true;
        }

        message = errorElement.GetRawText();
        return !string.IsNullOrWhiteSpace(message);
    }

    public static string RedactUrl(string url, string? apiKey)
    {
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        var redacted = url;
        var queryIndex = redacted.IndexOf('?');
        if (queryIndex >= 0)
        {
            var fragmentIndex = redacted.IndexOf('#', queryIndex);
            redacted = fragmentIndex >= 0
                ? string.Concat(redacted.AsSpan(0, queryIndex), "?", RedactedPlaceholder, redacted.AsSpan(fragmentIndex))
                : string.Concat(redacted.AsSpan(0, queryIndex), "?", RedactedPlaceholder);
        }

        return RedactSecret(redacted, apiKey);
    }

    public static string RedactSecret(string text, string? apiKey)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(apiKey))
        {
            return text;
        }

        var trimmedKey = apiKey.Trim();
        var result = text.Replace(trimmedKey, RedactedPlaceholder, StringComparison.Ordinal);

        if (!string.Equals(apiKey, trimmedKey, StringComparison.Ordinal))
        {
            result = result.Replace(apiKey, RedactedPlaceholder, StringComparison.Ordinal);
        }

        var escapedKey = Uri.EscapeDataString(trimmedKey);
        if (!string.Equals(escapedKey, trimmedKey, StringComparison.Ordinal))
        {
            result = result.Replace(escapedKey, RedactedPlaceholder, StringComparison.Ordinal);
        }

        return result;
    }

    public static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string providerLabel,
        string url,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var redactedBody = RedactSecret(errorBody, apiKey);
        var snippet = redactedBody.Length > MaxErrorSnippetLength
            ? redactedBody[..MaxErrorSnippetLength]
            : redactedBody;
        var redactedUrl = RedactUrl(url, apiKey);

        throw new HttpRequestException(
            $"{providerLabel} request to '{redactedUrl}' failed with HTTP {(int)response.StatusCode} ({response.StatusCode}): {snippet}",
            inner: null,
            statusCode: response.StatusCode);
    }
}
