using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

// Szenen (bei Harmony „Aktivitäten“): Zielzustand pro Gerät plus zusätzliche Schritte.
// Geräte, die in einer Szene nicht vorkommen, werden beim Start ausgeschaltet.

/// <summary>Ein Gerät in einer Szene. Es wird eingeschaltet; Eingang und Lautstärke sind optional.</summary>
public sealed record SceneDevice(int DeviceId, string? Input = null, decimal? Volume = null);

[JsonConverter(typeof(JsonStringEnumConverter<SceneStepKind>))]
public enum SceneStepKind
{
    /// <summary>Befehl an ein Gerät, z. B. „Home“ an die Shield.</summary>
    Command,
    /// <summary>Wartezeit in Millisekunden.</summary>
    Delay,
}

/// <summary>Zusätzlicher Schritt, läuft der Reihe nach, wenn alle Geräte ihren Zielzustand haben.</summary>
public sealed record SceneStep(SceneStepKind Kind, int? DeviceId = null, string? Command = null, int? DelayMs = null);

/// <summary>Eine Taste abweichend von ihrer Gruppe belegen, z. B. „Info“ → Bluetooth-Tastatur „Key_i“.</summary>
/// <param name="Key">Logische Taste (Kennung aus <see cref="RemoteKeys"/>).</param>
public sealed record SceneKeyBinding(string Key, int DeviceId, string Command);

/// <summary>Zusätzliche Taste mit eigener Beschriftung, z. B. „EPG“ → Bluetooth-Tastatur „Key_e“.</summary>
public sealed record SceneExtraKey(string Label, int DeviceId, string Command);

/// <summary>
/// Tastenbelegung einer Szene: Jede Tastengruppe (<see cref="RemoteKeys.Groups"/>) geht an ein Gerät; das bekommt
/// die Tasten der Gruppe, die es kennt. Einzelne Tasten lassen sich abweichend belegen, Zusatztasten kommen hinzu.
/// </summary>
/// <param name="Groups">Gruppe (z. B. „Volume“) → Geräte-ID.</param>
/// <param name="Keyboard">Gerät, das Tasten einer Tastatur ohne Belegung unverändert bekommt (Buchstaben, Leertaste …),
/// z. B. die Bluetooth-Tastatur (<see cref="DeviceCapabilities.Keyboard"/>).</param>
public sealed record SceneKeys(
    IReadOnlyDictionary<string, int>? Groups = null,
    IReadOnlyList<SceneKeyBinding>? Overrides = null,
    IReadOnlyList<SceneExtraKey>? Extras = null,
    int? Keyboard = null)
{
    public static SceneKeys Empty { get; } = new();
}

/// <summary>Szene anlegen oder ändern.</summary>
/// <param name="Icon">Symbol auf der Startseite, z. B. „tv“, „movie“, „music“ (siehe <see cref="SceneIcons"/>).</param>
public sealed record SceneRequest(
    string Name,
    IReadOnlyList<SceneDevice> Devices,
    IReadOnlyList<SceneStep>? Steps = null,
    string? Icon = null,
    SceneKeys? Keys = null);

public sealed record SceneInfo(
    int Id,
    string Name,
    string Icon,
    IReadOnlyList<SceneDevice> Devices,
    IReadOnlyList<SceneStep> Steps,
    SceneKeys Keys);

[JsonConverter(typeof(JsonStringEnumConverter<SceneTaskState>))]
public enum SceneTaskState
{
    Pending,
    Running,
    Done,
    /// <summary>Nicht nötig oder nicht möglich, aber kein Fehler (z. B. Gerät ohne Rückmeldung nicht erreichbar).</summary>
    Skipped,
    Failed,
    /// <summary>Abgebrochen, weil eine andere Szene gestartet wurde.</summary>
    Cancelled,
}

/// <summary>Ein Arbeitsschritt beim Starten einer Szene, z. B. „LG: Eingang HDMI 3“.</summary>
public sealed record SceneTask(int? DeviceId, string Device, string Action, SceneTaskState State, string? Message = null);

/// <summary>
/// Aktive Szene und Fortschritt des letzten Ablaufs. <paramref name="Running"/> mit <paramref name="TargetSceneId"/> = null
/// heißt: alles wird ausgeschaltet.
/// </summary>
public sealed record SceneStatus(
    int? ActiveSceneId,
    bool Running,
    int? TargetSceneId,
    IReadOnlyList<SceneTask> Tasks,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? FinishedAt = null)
{
    public static SceneStatus Idle { get; } = new(null, false, null, []);

    /// <summary>Mindestens ein Schritt ist fehlgeschlagen.</summary>
    public bool HasErrors => Tasks.Any(t => t.State == SceneTaskState.Failed);
}

/// <summary>Symbole für Szenen. Die Oberfläche ordnet jedem ein Bild zu, unbekannte werden zu <see cref="Default"/>.</summary>
public static class SceneIcons
{
    public const string Default = "tv";

    public static IReadOnlyList<string> All { get; } = ["tv", "movie", "music", "radio", "game", "media", "power"];
}
