namespace AITranslate.Core.Platform;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Meta = 8
}

public static class HotkeyParser
{
    public static bool TryParse(string? gesture, out HotkeyModifiers modifiers, out string key)
    {
        modifiers = HotkeyModifiers.None;
        key = string.Empty;

        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        var parts = gesture.Split('+');
        if (parts.Length < 2)
        {
            return false;
        }

        var parsedModifiers = HotkeyModifiers.None;
        string? parsedKey = null;

        foreach (var rawPart in parts)
        {
            var token = rawPart.Trim();
            if (token.Length == 0)
            {
                return false;
            }

            if (TryParseModifier(token, out var modifier))
            {
                if ((parsedModifiers & modifier) != 0)
                {
                    return false;
                }

                parsedModifiers |= modifier;
                continue;
            }

            if (parsedKey is not null)
            {
                return false;
            }

            if (!TryNormalizeKey(token, out var normalizedKey))
            {
                return false;
            }

            parsedKey = normalizedKey;
        }

        if (parsedModifiers == HotkeyModifiers.None || string.IsNullOrEmpty(parsedKey))
        {
            return false;
        }

        modifiers = parsedModifiers;
        key = parsedKey;
        return true;
    }

    public static bool TryNormalize(string? gesture, out string normalized)
    {
        if (!TryParse(gesture, out var modifiers, out var key))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = Format(modifiers, key);
        return true;
    }

    public static string Normalize(string? gesture) =>
        TryNormalize(gesture, out var normalized) ? normalized : string.Empty;

    public static string Format(HotkeyModifiers modifiers, string key)
    {
        var tokens = new List<string>(5);
        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            tokens.Add("Ctrl");
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            tokens.Add("Alt");
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            tokens.Add("Shift");
        }

        if ((modifiers & HotkeyModifiers.Meta) != 0)
        {
            tokens.Add("Win");
        }

        tokens.Add(key);
        return string.Join('+', tokens);
    }

    private static bool TryParseModifier(string token, out HotkeyModifiers modifier)
    {
        modifier = token.ToLowerInvariant() switch
        {
            "ctrl" or "control" => HotkeyModifiers.Control,
            "alt" or "option" => HotkeyModifiers.Alt,
            "shift" => HotkeyModifiers.Shift,
            "win" or "super" or "cmd" or "command" or "meta" => HotkeyModifiers.Meta,
            _ => HotkeyModifiers.None
        };

        return modifier != HotkeyModifiers.None;
    }

    private static bool TryNormalizeKey(string token, out string normalizedKey)
    {
        normalizedKey = string.Empty;

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                normalizedKey = ch.ToString();
                return true;
            }

            return false;
        }

        var upper = token.ToUpperInvariant();
        if (upper.Length is 2 or 3 && upper[0] == 'F' && int.TryParse(upper[1..], out var fn) && fn is >= 1 and <= 12)
        {
            normalizedKey = $"F{fn}";
            return true;
        }

        switch (upper)
        {
            case "SPACE":
                normalizedKey = "Space";
                return true;
            case "TAB":
                normalizedKey = "Tab";
                return true;
            case "ENTER":
            case "RETURN":
                normalizedKey = "Enter";
                return true;
            case "ESCAPE":
            case "ESC":
                normalizedKey = "Escape";
                return true;
            default:
                return false;
        }
    }
}
