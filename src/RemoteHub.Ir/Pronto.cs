using System.Globalization;

namespace RemoteHub.Ir;

/// <summary>
/// Pronto-Hex (Philips Pronto, z. B. aus Code-Datenbanken): <c>0000 FREQ N1 N2</c>, dann N1 einmalige und N2
/// wiederholte Paare aus Puls und Pause, gemessen in Trägerperioden. Träger = 1 / (FREQ × 0,241246 µs).
/// Unterstützt werden nur modulierte Codes (0000), keine unmodulierten (0100).
/// </summary>
public static class Pronto
{
    private const double UnitMicroseconds = 0.241246;

    public static bool TryParse(string text, out IrCode code, out string error)
    {
        code = null!;
        var words = new List<int>();
        foreach (var part in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length != 4 || !int.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var word))
            {
                error = $"Pronto: '{part}' ist kein vierstelliger Hex-Wert";
                return false;
            }
            words.Add(word);
        }
        if (words.Count < 6)
        {
            error = "Pronto: zu kurz";
            return false;
        }
        if (words[0] != 0x0000)
        {
            error = "Pronto: nur modulierte Codes (beginnend mit 0000) werden unterstützt";
            return false;
        }
        var frequency = words[1];
        var once = words[2];
        var repeat = words[3];
        if (frequency == 0 || words.Count != 4 + (2 * (once + repeat)))
        {
            error = $"Pronto: Länge passt nicht (erwartet {4 + (2 * (once + repeat))} Werte, gefunden {words.Count})";
            return false;
        }
        var periodMicroseconds = frequency * UnitMicroseconds;
        var carrier = (int)Math.Round(1_000_000 / periodMicroseconds);
        // Einmaliger Teil, sonst der wiederholte (viele Datenbanken legen den ganzen Code dort ab); beide beginnen ab Wort 4
        var pairs = once > 0 ? once : repeat;
        var durations = words.Skip(4).Take(2 * pairs)
            .Select(periods => (int)Math.Round(periods * periodMicroseconds))
            .ToList();
        code = IrCode.FromRaw(carrier, durations);
        error = "";
        return true;
    }
}
