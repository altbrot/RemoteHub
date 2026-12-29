using System.Collections.Frozen;

namespace RemoteHub.Contracts;

/// <summary>Strg, Umschalt, Alt und Meta; Bits wie im Tastaturbericht von USB-HID.</summary>
[Flags]
public enum KeyboardModifiers : byte
{
    None = 0,
    LeftCtrl = 0x01,
    LeftShift = 0x02,
    LeftAlt = 0x04,
    LeftMeta = 0x08,
    RightCtrl = 0x10,
    RightShift = 0x20,
    RightAlt = 0x40,
    RightMeta = 0x80,
}

/// <summary>
/// Tasten einer Tastatur, die eine physische Fernbedienung unverändert an die Tastatur der Szene durchreicht
/// (Buchstaben, Ziffern, Satzzeichen, Leertaste …): Linux-Tastenname → HID-Usage (Seite 0x07, höchstens 0x65 wie im
/// Bericht der Bluetooth-Tastatur). Durchgereicht wird die Position der Taste; welches Zeichen ankommt, bestimmt das
/// Tastaturlayout, das am Zielgerät für die Tastatur eingestellt ist.
/// </summary>
public static class KeyboardKeys
{
    private static readonly FrozenDictionary<string, ushort> Usages = BuildUsages();

    private static readonly FrozenDictionary<string, KeyboardModifiers> ModifierKeys = new Dictionary<string, KeyboardModifiers>
    {
        ["KEY_LEFTCTRL"] = KeyboardModifiers.LeftCtrl, ["KEY_LEFTSHIFT"] = KeyboardModifiers.LeftShift,
        ["KEY_LEFTALT"] = KeyboardModifiers.LeftAlt, ["KEY_LEFTMETA"] = KeyboardModifiers.LeftMeta,
        ["KEY_RIGHTCTRL"] = KeyboardModifiers.RightCtrl, ["KEY_RIGHTSHIFT"] = KeyboardModifiers.RightShift,
        ["KEY_RIGHTALT"] = KeyboardModifiers.RightAlt, ["KEY_RIGHTMETA"] = KeyboardModifiers.RightMeta,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["SPACE"] = "Leertaste", ["BACKSPACE"] = "Rücktaste", ["DELETE"] = "Entf", ["ENTER"] = "Enter", ["ESC"] = "Esc",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly (KeyboardModifiers Mask, string Name)[] ModifierNames =
    [
        (KeyboardModifiers.LeftCtrl | KeyboardModifiers.RightCtrl, "Strg"),
        (KeyboardModifiers.LeftShift | KeyboardModifiers.RightShift, "Umschalt"),
        (KeyboardModifiers.LeftAlt, "Alt"),
        (KeyboardModifiers.RightAlt, "AltGr"),
        (KeyboardModifiers.LeftMeta | KeyboardModifiers.RightMeta, "Meta"),
    ];

    private static FrozenDictionary<string, ushort> BuildUsages()
    {
        var usages = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        for (var c = 'A'; c <= 'Z'; c++)
        {
            usages[$"KEY_{c}"] = (ushort)(0x04 + c - 'A');
        }
        for (var n = 1; n <= 9; n++)
        {
            usages[$"KEY_{n}"] = (ushort)(0x1E + n - 1);
            usages[$"KEY_KP{n}"] = (ushort)(0x59 + n - 1);
        }
        usages["KEY_0"] = 0x27;
        usages["KEY_KP0"] = 0x62;
        for (var f = 1; f <= 12; f++)
        {
            usages[$"KEY_F{f}"] = (ushort)(0x3A + f - 1);
        }
        string[] rest =
        [
            "ENTER", "ESC", "BACKSPACE", "TAB", "SPACE", "MINUS", "EQUAL", "LEFTBRACE", "RIGHTBRACE", "BACKSLASH",
        ];
        for (var i = 0; i < rest.Length; i++)
        {
            usages[$"KEY_{rest[i]}"] = (ushort)(0x28 + i);
        }
        // 0x32 (Nicht-US #) meldet Linux ebenfalls als KEY_BACKSLASH
        string[] punctuation = ["SEMICOLON", "APOSTROPHE", "GRAVE", "COMMA", "DOT", "SLASH", "CAPSLOCK"];
        for (var i = 0; i < punctuation.Length; i++)
        {
            usages[$"KEY_{punctuation[i]}"] = (ushort)(0x33 + i);
        }
        string[] navigation =
        [
            "SYSRQ", "SCROLLLOCK", "PAUSE", "INSERT", "HOME", "PAGEUP", "DELETE", "END", "PAGEDOWN",
            "RIGHT", "LEFT", "DOWN", "UP", "NUMLOCK", "KPSLASH", "KPASTERISK", "KPMINUS", "KPPLUS", "KPENTER",
        ];
        for (var i = 0; i < navigation.Length; i++)
        {
            usages[$"KEY_{navigation[i]}"] = (ushort)(0x46 + i);
        }
        usages["KEY_KPDOT"] = 0x63;
        // Taste zwischen linker Umschalttaste und Y auf europäischen Tastaturen (<>|)
        usages["KEY_102ND"] = 0x64;
        usages["KEY_COMPOSE"] = 0x65;
        return usages.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Taste einer Tastatur (ohne Strg, Umschalt, Alt, Meta), lässt sich durchreichen.</summary>
    public static bool IsKey(string button) => Usages.ContainsKey(button);

    public static ushort? Usage(string button) => Usages.TryGetValue(button, out var usage) ? usage : null;

    /// <summary>Strg, Umschalt, Alt oder Meta; die wirken nur zusammen mit der nächsten Taste.</summary>
    public static KeyboardModifiers? Modifier(string button) => ModifierKeys.TryGetValue(button, out var modifier) ? modifier : null;

    /// <summary>Zum Anzeigen, z. B. „Umschalt+A“ oder „Rücktaste“.</summary>
    public static string Describe(string button, KeyboardModifiers modifiers)
    {
        var name = button.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase) ? button[4..] : button;
        name = Names.GetValueOrDefault(name) ?? name;
        return string.Concat(ModifierNames.Where(m => (modifiers & m.Mask) != 0).Select(m => m.Name + "+")) + name;
    }
}
