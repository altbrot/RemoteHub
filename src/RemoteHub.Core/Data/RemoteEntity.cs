using RemoteHub.Contracts;

namespace RemoteHub.Core.Data;

/// <summary>Eine Fernbedienung, die der Hub verwendet. Erkannt wird sie über ihre Kennung (Bus, Hersteller, Produkt).</summary>
public sealed class RemoteEntity
{
    public int Id { get; set; }

    /// <summary>z. B. „usb:1997:2433“, siehe <see cref="Remotes.RemoteGrouping.Identity"/>.</summary>
    public required string Identity { get; set; }

    public required string Name { get; set; }

    /// <summary>Aus: bleibt gespeichert, wird aber nicht belegt (andere Programme bekommen die Tasten).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Eigene Belegung (JSON-Spalte); wird nie verändert, nur ersetzt (unveränderliche Records).</summary>
    public List<RemoteButtonMapping> Buttons { get; set; } = [];
}
