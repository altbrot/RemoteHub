using RemoteHub.Contracts;

namespace RemoteHub.Web.Components;

/// <summary>Wirkungen einer Fernbedienungstaste als Text, mit Namen von Geräten und Szenen.</summary>
public static class RemoteActionText
{
    /// <summary>Auswahl im Dialog, in dieser Reihenfolge.</summary>
    public static IReadOnlyList<RemoteActionKind> Kinds { get; } =
    [
        RemoteActionKind.Key, RemoteActionKind.Extra, RemoteActionKind.Keyboard, RemoteActionKind.Command,
        RemoteActionKind.Scene, RemoteActionKind.AllOff, RemoteActionKind.Event, RemoteActionKind.None,
    ];

    public static string KindLabel(RemoteActionKind kind) => kind switch
    {
        RemoteActionKind.Key => "Taste der Szene",
        RemoteActionKind.Extra => "Zusatztaste der Szene",
        RemoteActionKind.Keyboard => "Tastatur der Szene",
        RemoteActionKind.Command => "Gerätebefehl",
        RemoteActionKind.Scene => "Szene starten",
        RemoteActionKind.AllOff => "Alles aus",
        RemoteActionKind.Event => "Ereignis an FHEM/HA",
        _ => "Keine Wirkung",
    };

    public static string Describe(RemoteAction action, IReadOnlyList<DeviceInfo>? devices, IReadOnlyList<SceneInfo>? scenes) => action.Kind switch
    {
        RemoteActionKind.Extra => $"Zusatztaste „{action.Extra}“",
        RemoteActionKind.Keyboard => "an die Tastatur der Szene",
        RemoteActionKind.Command when devices?.FirstOrDefault(d => d.Id == action.DeviceId) is { } device =>
            $"{device.Name}: {CommandText.Label(device.Capabilities.Commands, action.Command)}",
        RemoteActionKind.Command => $"Gerät {action.DeviceId}: {action.Command}",
        RemoteActionKind.Scene => $"Szene „{scenes?.FirstOrDefault(s => s.Id == action.SceneId)?.Name ?? action.SceneId?.ToString()}“",
        _ => action.Label,
    };
}
