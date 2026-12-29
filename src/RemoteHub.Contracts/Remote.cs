namespace RemoteHub.Contracts;

/// <summary>Gruppe logischer Tasten, die eine Szene gemeinsam einem Gerät zuordnet.</summary>
public sealed record KeyGroup(string Id, string Label, IReadOnlyList<DeviceCommand> Keys);

/// <summary>
/// Die logischen Tasten der Fernbedienung, gleich für virtuelle und (ab Phase 2) physische Fernbedienungen.
/// Kennungen sind die von <see cref="StandardCommands"/>; eine Taste geht an den gleichnamigen Befehl des Geräts.
/// </summary>
public static class RemoteKeys
{
    public static KeyGroup Volume { get; } = new("Volume", "Lautstärke", StandardCommands.Volume);

    public static KeyGroup Navigation { get; } = new("Navigation", "Steuerkreuz und Menüs",
        [.. StandardCommands.Navigation, StandardCommands.Info, StandardCommands.Exit]);

    public static KeyGroup Playback { get; } = new("Playback", "Wiedergabe",
    [
        StandardCommands.PlayPause, StandardCommands.Play, StandardCommands.Pause, StandardCommands.Stop,
        StandardCommands.Rewind, StandardCommands.FastForward, StandardCommands.Previous, StandardCommands.Next,
    ]);

    public static KeyGroup Channels { get; } = new("Channels", "Ziffern, Kanäle und Programm",
        [.. StandardCommands.Digits, StandardCommands.ChannelUp, StandardCommands.ChannelDown, StandardCommands.Guide]);

    public static KeyGroup Colors { get; } = new("Colors", "Farbtasten", StandardCommands.Colors);

    public static IReadOnlyList<KeyGroup> Groups { get; } = [Volume, Navigation, Playback, Channels, Colors];

    public static IReadOnlyList<DeviceCommand> All { get; } = [.. Groups.SelectMany(g => g.Keys)];

    /// <summary>Tasten, die beim Festhalten wiederholt werden (virtuelle und physische Fernbedienung).</summary>
    public static IReadOnlySet<string> Repeatable { get; } = new HashSet<string>(
        [StandardCommands.VolumeUp.Id, StandardCommands.VolumeDown.Id,
         StandardCommands.Up.Id, StandardCommands.Down.Id, StandardCommands.Left.Id, StandardCommands.Right.Id,
         StandardCommands.ChannelUp.Id, StandardCommands.ChannelDown.Id],
        StringComparer.OrdinalIgnoreCase);

    public static KeyGroup? GroupOf(string key) =>
        Groups.FirstOrDefault(g => g.Keys.Any(k => string.Equals(k.Id, key, StringComparison.OrdinalIgnoreCase)));

    public static DeviceCommand? Find(string key) =>
        All.FirstOrDefault(k => string.Equals(k.Id, key, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Belegte Taste der aktiven Szene: an welches Gerät mit welchem Befehl sie geht.</summary>
public sealed record RemoteKey(string Key, string Label, int DeviceId, string Device, string Command);

/// <summary>Zusatztaste der aktiven Szene; ausgelöst über ihre Nummer.</summary>
public sealed record RemoteExtraKey(int Index, string Label, int DeviceId, string Device);

/// <summary>Was die Fernbedienung in der aktiven Szene kann. Ohne aktive Szene leer.</summary>
public sealed record RemoteLayout(int? SceneId, string? SceneName, IReadOnlyList<RemoteKey> Keys, IReadOnlyList<RemoteExtraKey> Extras)
{
    public static RemoteLayout Empty { get; } = new(null, null, [], []);
}
