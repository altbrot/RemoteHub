namespace RemoteHub.Bluetooth;

/// <summary>Eine Taste: Tastatur-Usage (Seite 0x07) mit Modifikatoren oder Consumer-Usage (Seite 0x0C, Medientasten).</summary>
public readonly record struct HidKey(ushort Usage, byte Modifiers = 0, bool Consumer = false);

/// <summary>
/// Tastennamen → HID-Usages. Buchstaben und Ziffern nach US-Belegung, so wie sie ein Android-TV-Gerät
/// für eine Tastatur ohne eingestelltes Layout annimmt. Modifikatoren als Präfix: CTRL+, SHIFT+, ALT+, META+.
/// </summary>
public static class HidKeys
{
    public const byte LeftCtrl = 0x01;
    public const byte LeftShift = 0x02;
    public const byte LeftAlt = 0x04;
    public const byte LeftMeta = 0x08;

    private static readonly Dictionary<string, HidKey> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ENTER"] = new(0x28), ["RETURN"] = new(0x28), ["ESC"] = new(0x29), ["ESCAPE"] = new(0x29),
        ["BACKSPACE"] = new(0x2A), ["TAB"] = new(0x2B), ["SPACE"] = new(0x2C),
        ["MINUS"] = new(0x2D), ["EQUAL"] = new(0x2E), ["PLUS"] = new(0x2E, LeftShift),
        ["COMMA"] = new(0x36), ["PERIOD"] = new(0x37), ["DOT"] = new(0x37), ["SLASH"] = new(0x38),
        ["RIGHT"] = new(0x4F), ["LEFT"] = new(0x50), ["DOWN"] = new(0x51), ["UP"] = new(0x52),
        ["INSERT"] = new(0x49), ["HOME"] = new(0x4A), ["PAGEUP"] = new(0x4B), ["DELETE"] = new(0x4C),
        ["END"] = new(0x4D), ["PAGEDOWN"] = new(0x4E), ["CONTEXTMENU"] = new(0x65),
        // Consumer Control (Medientasten)
        ["PLAYPAUSE"] = new(0xCD, Consumer: true), ["STOP"] = new(0xB7, Consumer: true),
        ["NEXT"] = new(0xB5, Consumer: true), ["PREVIOUS"] = new(0xB6, Consumer: true),
        ["FASTFORWARD"] = new(0xB3, Consumer: true), ["REWIND"] = new(0xB4, Consumer: true),
        ["VOLUMEUP"] = new(0xE9, Consumer: true), ["VOLUMEDOWN"] = new(0xEA, Consumer: true), ["MUTE"] = new(0xE2, Consumer: true),
        ["MENU"] = new(0x40, Consumer: true), ["SEARCH"] = new(0x221, Consumer: true),
        ["BROWSERHOME"] = new(0x223, Consumer: true), ["BACK"] = new(0x224, Consumer: true),
    };

    public static bool TryParse(string text, out HidKey key)
    {
        key = default;
        byte modifiers = 0;
        var parts = text.Trim().Split('+');
        // „PLUS“ als letzte Taste ist erlaubt, ein einzelnes „+“ nicht
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL": modifiers |= LeftCtrl; break;
                case "SHIFT": modifiers |= LeftShift; break;
                case "ALT": modifiers |= LeftAlt; break;
                case "META": case "WIN": modifiers |= LeftMeta; break;
                default: return false;
            }
        }
        var name = parts[^1];
        if (name.Length == 1 && TryParseChar(name[0], out key))
        {
            key = key with { Modifiers = (byte)(key.Modifiers | modifiers) };
            return true;
        }
        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name[1..], out var function) && function is >= 1 and <= 12)
        {
            key = new HidKey((ushort)(0x3A + function - 1), modifiers);
            return true;
        }
        if (Named.TryGetValue(name, out var named))
        {
            key = named with { Modifiers = (byte)(named.Modifiers | modifiers) };
            return true;
        }
        return false;
    }

    /// <summary>Ein Zeichen nach US-Belegung: a–z, A–Z (mit Shift), 0–9, Leerzeichen und einige Satzzeichen.</summary>
    public static bool TryParseChar(char c, out HidKey key)
    {
        key = c switch
        {
            >= 'a' and <= 'z' => new HidKey((ushort)(0x04 + c - 'a')),
            >= 'A' and <= 'Z' => new HidKey((ushort)(0x04 + c - 'A'), LeftShift),
            >= '1' and <= '9' => new HidKey((ushort)(0x1E + c - '1')),
            '0' => new HidKey(0x27),
            ' ' => new HidKey(0x2C),
            '-' => new HidKey(0x2D),
            '=' => new HidKey(0x2E),
            '.' => new HidKey(0x37),
            ',' => new HidKey(0x36),
            '/' => new HidKey(0x38),
            _ => default,
        };
        return key.Usage != 0;
    }
}
