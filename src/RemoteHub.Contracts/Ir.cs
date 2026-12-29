namespace RemoteHub.Contracts;

/// <summary>
/// Angelernter IR-Code eines IR-Geräts. Kennungen: <c>Power</c> (umschalten), <c>PowerOn</c>, <c>PowerOff</c>,
/// <c>Input:&lt;Name&gt;</c> für Eingänge, sonst Befehle (z. B. <c>VolumeUp</c>, <c>Digit1</c>, <c>Custom_1</c>).
/// </summary>
/// <param name="Code">Z. B. <c>nec:0x0408</c>, <c>raw:38000:9000 4500 …</c> oder ein Pronto-Code.</param>
/// <param name="Repeats">So oft wird der Rahmen gesendet (Sony-Geräte brauchen meist 3).</param>
/// <param name="Description">Nur in Antworten: Kurzbeschreibung des Codes, z. B. „NEC 0x408“.</param>
public sealed record IrCommandCode(string Id, string Label, string Code, int Repeats = 1, string? Description = null);

public static class IrCommandIds
{
    public const string Power = "Power";
    public const string PowerOn = "PowerOn";
    public const string PowerOff = "PowerOff";
    public const string InputPrefix = "Input:";
    public const string CustomPrefix = "Custom_";
}

/// <summary>IR-Hardware des Hubs. <paramref name="Decoders"/>: eingeschaltete Kernel-Decoder des Empfängers.</summary>
public sealed record IrHardwareInfo(string? Transmitter, string? Receiver, IReadOnlyList<string> Decoders, string? Error);

/// <summary>Ergebnis des Anlernens: der vorgeschlagene Code (erkanntes Protokoll, sonst Rohdaten).</summary>
public sealed record IrLearnResponse(bool Received, string? Code = null, string? Description = null, int Repeats = 1, string? Raw = null, int Frames = 0);

public sealed record IrSendRequest(string Code, int Repeats = 1);

/// <summary>Vermuteten Zustand eines Geräts ohne Rückmeldung korrigieren („Hilfe“), ohne etwas zu senden.</summary>
public sealed record AssumedStateRequest(PowerState Power, string? Input = null);
