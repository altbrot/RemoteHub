namespace RemoteHub.Core.Remotes;

/// <summary>Zeiten der physischen Fernbedienung (Konfiguration <c>RemoteHub:Remotes</c>).</summary>
public sealed class RemoteOptions
{
    public const string Section = "RemoteHub:Remotes";

    /// <summary>Festhalten: erste Wiederholung nach dieser Zeit (wie die virtuelle Fernbedienung).</summary>
    public TimeSpan RepeatDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Abstand der Wiederholungen; dauert ein Befehl länger, kommt die nächste erst danach.</summary>
    public TimeSpan RepeatInterval { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Ab dieser Haltezeit gilt ein Druck als lang (nur bei Tasten mit eigener Wirkung für den langen Druck).</summary>
    public TimeSpan LongPress { get; set; } = TimeSpan.FromMilliseconds(600);

    /// <summary>Wiederholen endet spätestens hier, falls das Loslassen verloren geht (z. B. Funkabbruch).</summary>
    public TimeSpan MaxHold { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>So oft sucht die evdev-Quelle nach neu angesteckten Geräten.</summary>
    public TimeSpan ScanInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Simulierte Fernbedienung für Entwicklung und Tests (Fake-Treiber).</summary>
    public bool Simulated { get; set; }
}
