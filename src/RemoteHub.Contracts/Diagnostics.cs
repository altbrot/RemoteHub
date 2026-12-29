namespace RemoteHub.Contracts;

/// <summary>Laufzeitwerte des Servers, Grundlage für die Messungen in Phase 0.</summary>
public sealed record DiagnosticsInfo(
    string Version,
    string Framework,
    string RuntimeIdentifier,
    string OsDescription,
    string ProcessArchitecture,
    int ProcessorCount,
    double? StartupMilliseconds,
    TimeSpan Uptime,
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    long ManagedHeapBytes,
    long TotalCommittedBytes,
    bool ServerGc,
    bool ConcurrentGc,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    int LiveClients,
    PanelInfo Panel);

/// <summary>Wird regelmäßig über SignalR an alle verbundenen Oberflächen gesendet.</summary>
public sealed record LiveTick(DateTimeOffset ServerTime, long WorkingSetBytes, int LiveClients);

public static class LiveHubMethods
{
    public const string Path = "/hubs/live";
    public const string Tick = "Tick";

    /// <summary>Zustand, Fähigkeiten oder Konfiguration eines Geräts haben sich geändert (Nutzlast: <see cref="DeviceInfo"/>).</summary>
    public const string DeviceChanged = "DeviceChanged";

    /// <summary>Gerät wurde gelöscht (Nutzlast: Geräte-ID).</summary>
    public const string DeviceRemoved = "DeviceRemoved";

    /// <summary>Aktive Szene oder Fortschritt eines Ablaufs (Nutzlast: <see cref="SceneStatus"/>).</summary>
    public const string SceneStatus = "SceneStatus";

    /// <summary>Szenen wurden angelegt, geändert oder gelöscht (ohne Nutzlast, die Liste neu laden).</summary>
    public const string ScenesChanged = "ScenesChanged";

    /// <summary>Fernbedienung angesteckt, abgezogen, übernommen oder geändert (ohne Nutzlast, die Liste neu laden).</summary>
    public const string RemotesChanged = "RemotesChanged";

    /// <summary>Taste an einer verwendeten Fernbedienung gedrückt (Nutzlast: <see cref="RemoteButtonEvent"/>).</summary>
    public const string RemoteButton = "RemoteButton";
}
