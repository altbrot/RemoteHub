using System.Globalization;
using RemoteHub.Contracts;

namespace RemoteHub.Drivers.Denon;

/// <summary>
/// Denon/Marantz-Steuerprotokoll (Telnet, Port 23): ASCII-Zeilen mit CR am Ende.
/// Lautstärke ist immer die absolute Skala 0–98 (80 = 0 dB); drei Ziffern sind halbe Schritte (MV255 = 25,5).
/// </summary>
internal static class DenonProtocol
{
    public const decimal VolumeMax = 98;
    public const decimal VolumeStep = 0.5m;

    /// <summary>25 → "25", 25,5 → "255", 5 → "05", 5,5 → "055".</summary>
    public static string FormatVolume(decimal volume)
    {
        var whole = (int)Math.Floor(volume);
        var half = volume - whole >= 0.5m;
        return whole.ToString("00", CultureInfo.InvariantCulture) + (half ? "5" : "");
    }

    /// <summary>"25" → 25, "255" → 25,5, "99" (= „---“, ganz leise) → 0.</summary>
    public static decimal? ParseVolume(string digits)
    {
        if (digits.Length is < 2 or > 3 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }
        var whole = int.Parse(digits[..2], CultureInfo.InvariantCulture);
        if (whole == 99)
        {
            return 0;
        }
        return digits.Length == 3 ? whole + 0.5m : whole;
    }

    /// <summary>
    /// Übernimmt eine Statuszeile in den Zustand. <paramref name="maxVolume"/> ist gesetzt,
    /// wenn die Zeile das Lautstärkelimit meldet (MVMAX).
    /// </summary>
    public static DeviceState Apply(DeviceState state, string line, out decimal? maxVolume)
    {
        maxVolume = null;
        switch (line)
        {
            case "ZMON":
                return state with { Power = PowerState.On };
            case "ZMOFF":
            case "PWSTANDBY":
                return state with { Power = PowerState.Off };
            case "MUON":
                return state with { Muted = true };
            case "MUOFF":
                return state with { Muted = false };
        }

        if (line.StartsWith("MVMAX", StringComparison.Ordinal))
        {
            maxVolume = ParseVolume(line[5..].Trim());
            return state;
        }
        if (line.StartsWith("MV", StringComparison.Ordinal) && ParseVolume(line[2..]) is { } volume)
        {
            return state with { Volume = volume };
        }
        if (line.StartsWith("SI", StringComparison.Ordinal) && line.Length > 2)
        {
            return state with { Input = line[2..] };
        }
        return state;
    }

    /// <summary>
    /// Eingänge aus der Einstellung, z. B. "SAT/CBL=Sky, GAME=PS5, BD". Kürzel wie im Protokoll (SI…),
    /// der Name nach dem Gleichheitszeichen ist optional.
    /// </summary>
    public static List<DeviceInput> ParseInputs(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(entry =>
            {
                var parts = entry.Split('=', 2, StringSplitOptions.TrimEntries);
                var code = parts[0].ToUpperInvariant();
                var label = parts.Length == 2 && parts[1].Length > 0 ? parts[1] : code;
                return new DeviceInput(code, label);
            })
            .Where(i => i.Id.Length > 0)
            .DistinctBy(i => i.Id)
            .ToList();
}
