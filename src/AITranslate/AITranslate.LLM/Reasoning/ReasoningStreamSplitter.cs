using System.Text;

namespace AITranslate.LLM.Reasoning;

public sealed class ReasoningStreamSplitter
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _pending = new();
    private bool _inReasoning;

    public bool IsInReasoning => _inReasoning;

    public (string Content, string Reasoning) Feed(string? rawDelta)
    {
        if (string.IsNullOrEmpty(rawDelta))
        {
            return (string.Empty, string.Empty);
        }

        _pending.Append(rawDelta);

        var content = new StringBuilder();
        var reasoning = new StringBuilder();

        while (_pending.Length > 0)
        {
            var targetTag = _inReasoning ? CloseTag : OpenTag;
            var buffer = _pending.ToString();

            var tagIndex = buffer.IndexOf(targetTag, StringComparison.OrdinalIgnoreCase);
            if (tagIndex >= 0)
            {
                if (tagIndex > 0)
                {
                    AppendToActive(content, reasoning, buffer.AsSpan(0, tagIndex));
                }

                _pending.Remove(0, tagIndex + targetTag.Length);
                _inReasoning = !_inReasoning;
                continue;
            }

            var partialPrefixLength = FindTrailingPartialPrefixLength(buffer, targetTag);
            var safeLength = buffer.Length - partialPrefixLength;
            if (safeLength > 0)
            {
                AppendToActive(content, reasoning, buffer.AsSpan(0, safeLength));
                _pending.Remove(0, safeLength);
            }

            break;
        }

        return (content.ToString(), reasoning.ToString());
    }

    public (string Content, string Reasoning) Flush()
    {
        if (_pending.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var remaining = _pending.ToString();
        _pending.Clear();

        return _inReasoning
            ? (string.Empty, remaining)
            : (remaining, string.Empty);
    }

    private void AppendToActive(StringBuilder content, StringBuilder reasoning, ReadOnlySpan<char> text)
    {
        if (_inReasoning)
        {
            reasoning.Append(text);
        }
        else
        {
            content.Append(text);
        }
    }

    private static int FindTrailingPartialPrefixLength(string buffer, string targetTag)
    {
        var maxLen = Math.Min(buffer.Length, targetTag.Length - 1);
        for (var len = maxLen; len > 0; len--)
        {
            if (buffer.AsSpan(buffer.Length - len, len)
                .Equals(targetTag.AsSpan(0, len), StringComparison.OrdinalIgnoreCase))
            {
                return len;
            }
        }

        return 0;
    }
}
