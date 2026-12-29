using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

/// <summary>Farbe der Status-LED. Jede Grundfarbe ist nur an oder aus, Mischfarben entstehen aus mehreren.</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<LedColor>))]
public enum LedColor
{
    Off = 0,
    Red = 1,
    Green = 2,
    Blue = 4,
    Yellow = Red | Green,
    Cyan = Green | Blue,
    Magenta = Red | Blue,
    White = Red | Green | Blue,
}

/// <summary>Status-LED und Taster am Gehäuse, für die Diagnose.</summary>
/// <param name="Hardware">Wo LED und Taster angeschlossen sind, oder warum sie fehlen.</param>
/// <param name="Led">Farbe in diesem Moment (beim Blinken also an oder aus).</param>
/// <param name="State">Was die LED gerade anzeigt, z. B. „bereit“ oder „Szene läuft“.</param>
public sealed record PanelInfo(bool LedAvailable, bool ButtonAvailable, string Hardware, LedColor Led, string State);
