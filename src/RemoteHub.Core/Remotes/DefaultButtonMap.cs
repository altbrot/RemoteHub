using System.Collections.Frozen;
using RemoteHub.Contracts;

namespace RemoteHub.Core.Remotes;

/// <summary>
/// Standardbelegung: bekannte Tastencodes des Linux-Eingabesystems auf logische Tasten. Damit funktionieren übliche
/// Fernbedienungen (Medientasten, Pfeile, Ziffern) ohne Anlernen. Die Ein/Aus-Taste schaltet alles aus, wie bei Harmony.
/// </summary>
public static class DefaultButtonMap
{
    private static readonly (DeviceCommand Key, string[] Buttons)[] KeyButtons =
    [
        (StandardCommands.VolumeUp, ["KEY_VOLUMEUP"]),
        (StandardCommands.VolumeDown, ["KEY_VOLUMEDOWN"]),
        (StandardCommands.Mute, ["KEY_MUTE"]),
        (StandardCommands.Up, ["KEY_UP"]),
        (StandardCommands.Down, ["KEY_DOWN"]),
        (StandardCommands.Left, ["KEY_LEFT"]),
        (StandardCommands.Right, ["KEY_RIGHT"]),
        // Air-Mäuse schicken im Mausmodus Mausklicks: links = OK, rechts = Zurück
        (StandardCommands.Ok, ["KEY_ENTER", "KEY_KPENTER", "KEY_OK", "KEY_SELECT", "BTN_LEFT"]),
        (StandardCommands.Back, ["KEY_BACK", "KEY_ESC", "BTN_RIGHT"]),
        (StandardCommands.Home, ["KEY_HOMEPAGE", "KEY_HOME"]),
        (StandardCommands.Menu, ["KEY_MENU", "KEY_COMPOSE", "KEY_CONTEXT_MENU"]),
        (StandardCommands.Info, ["KEY_INFO"]),
        (StandardCommands.Exit, ["KEY_EXIT"]),
        (StandardCommands.PlayPause, ["KEY_PLAYPAUSE"]),
        (StandardCommands.Play, ["KEY_PLAY", "KEY_PLAYCD"]),
        (StandardCommands.Pause, ["KEY_PAUSE", "KEY_PAUSECD"]),
        (StandardCommands.Stop, ["KEY_STOP", "KEY_STOPCD"]),
        (StandardCommands.Rewind, ["KEY_REWIND"]),
        (StandardCommands.FastForward, ["KEY_FASTFORWARD"]),
        (StandardCommands.Previous, ["KEY_PREVIOUSSONG"]),
        (StandardCommands.Next, ["KEY_NEXTSONG"]),
        (StandardCommands.ChannelUp, ["KEY_CHANNELUP", "KEY_PAGEUP"]),
        (StandardCommands.ChannelDown, ["KEY_CHANNELDOWN", "KEY_PAGEDOWN"]),
        (StandardCommands.Guide, ["KEY_EPG", "KEY_PROGRAM"]),
        (StandardCommands.Red, ["KEY_RED"]),
        (StandardCommands.Green, ["KEY_GREEN"]),
        (StandardCommands.Yellow, ["KEY_YELLOW"]),
        (StandardCommands.Blue, ["KEY_BLUE"]),
        .. StandardCommands.Digits.Select((digit, n) => (digit, new[] { $"KEY_{n}", $"KEY_KP{n}", $"KEY_NUMERIC_{n}" })),
    ];

    /// <summary>In der Reihenfolge der logischen Tasten, zum Anzeigen.</summary>
    public static IReadOnlyList<RemoteButtonDefault> All { get; } =
    [
        .. KeyButtons.SelectMany(k => k.Buttons.Select(b => new RemoteButtonDefault(b, RemoteAction.ForKey(k.Key), k.Key.Label))),
        new RemoteButtonDefault("KEY_POWER", RemoteAction.AllOff, RemoteAction.AllOff.Label),
    ];

    private static readonly FrozenDictionary<string, RemoteAction> ByButton =
        All.ToFrozenDictionary(d => d.Button, d => d.Action, StringComparer.OrdinalIgnoreCase);

    public static RemoteAction? Find(string button) => ByButton.GetValueOrDefault(button);
}
