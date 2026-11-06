using System.Globalization;

namespace FluentSend.Desktop.Services;

internal sealed record SelectionShortcut
{
    private const uint Alt = 0x0001;
    private const uint Control = 0x0002;
    private const uint Shift = 0x0004;
    private const uint Space = 0x20;
    private const uint F1 = 0x70;

    private SelectionShortcut(uint modifiers, uint virtualKey, string displayName)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        DisplayName = displayName;
    }

    internal uint Modifiers { get; }
    internal uint VirtualKey { get; }
    public string DisplayName { get; }

    // Require two modifiers so the global shortcut does not intercept ordinary editor commands.
    // Windows reserves F12 for the debugger.
    public static SelectionShortcut? Parse(string? value)
    {
        var parts = (value ?? "Ctrl+Shift+F2").Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 3 or > 4) return null;

        uint modifiers = 0;
        foreach (var part in parts.AsSpan(0, parts.Length - 1))
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => Control,
                "ALT" => Alt,
                "SHIFT" => Shift,
                _ => 0u
            };
            if (modifier == 0 || (modifiers & modifier) != 0) return null;
            modifiers |= modifier;
        }

        var key = parts[^1];
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            key = key.ToUpperInvariant();
            return new SelectionShortcut(modifiers, key[0], ModifierPrefix(modifiers) + key);
        }

        if (key.Equals("Space", StringComparison.OrdinalIgnoreCase))
            return new SelectionShortcut(modifiers, Space, ModifierPrefix(modifiers) + "Space");

        if (key.Length is 2 or 3 && key[0] is 'F' or 'f' && key[1] != '0' &&
            uint.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var function) &&
            function is >= 1 and <= 24 and not 12)
        {
            return new SelectionShortcut(modifiers, F1 + function - 1,
                ModifierPrefix(modifiers) + key.ToUpperInvariant());
        }

        return null;
    }

    private static string ModifierPrefix(uint modifiers)
        => ((modifiers & Control) != 0 ? "Ctrl+" : "") +
           ((modifiers & Alt) != 0 ? "Alt+" : "") +
           ((modifiers & Shift) != 0 ? "Shift+" : "");
}
