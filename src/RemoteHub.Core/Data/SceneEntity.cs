using RemoteHub.Contracts;

namespace RemoteHub.Core.Data;

/// <summary>Eine Szene. Geräte und Schritte stehen als JSON in einer Spalte, wie die Einstellungen der Geräte.</summary>
public sealed class SceneEntity
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public string Icon { get; set; } = SceneIcons.Default;

    public List<SceneDevice> Devices { get; set; } = [];

    public List<SceneStep> Steps { get; set; } = [];

    /// <summary>Tastenbelegung; wird nie verändert, nur ersetzt (unveränderliche Records).</summary>
    public SceneKeys Keys { get; set; } = SceneKeys.Empty;

    public int SortOrder { get; set; }
}

/// <summary>Zustand des Hubs als Schlüssel/Wert, z. B. die aktive Szene. Übersteht Neustarts.</summary>
public sealed class HubStateEntity
{
    public required string Key { get; set; }

    public required string Value { get; set; }
}
