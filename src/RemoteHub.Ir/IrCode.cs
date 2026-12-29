using System.Globalization;
using System.Text;

namespace RemoteHub.Ir;

/// <summary>Protokolle, die der Kernel kodieren und erkennen kann (enum rc_proto aus linux/lirc.h).</summary>
public enum IrProtocol : ushort
{
    Rc5 = 2,
    Rc5x20 = 3,
    Rc5Sz = 4,
    Jvc = 5,
    Sony12 = 6,
    Sony15 = 7,
    Sony20 = 8,
    Nec = 9,
    Necx = 10,
    Nec32 = 11,
    Sanyo = 12,
    Rc6_0 = 15,
    Rc6_6a20 = 16,
    Rc6_6a24 = 17,
    Rc6_6a32 = 18,
    Rc6Mce = 19,
    Sharp = 20,
    Xmp = 21,
    Imon = 23,
    Rcmm12 = 24,
    Rcmm24 = 25,
    Rcmm32 = 26,
    XboxDvd = 27,
}

/// <summary>
/// Ein IR-Code: entweder Protokoll und Scancode (der Kernel erzeugt das Signal, z. B. <c>nec:0x0408</c>) oder Rohdaten
/// (Träger und Puls-/Pausenlängen in µs, beginnend und endend mit einem Puls, z. B. <c>raw:38000:9000 4500 560 …</c>).
/// Die Textform folgt bei Protokollen <c>ir-ctl -S</c>. Pronto-Codes (<c>0000 006D …</c>) werden beim Einlesen zu Rohdaten.
/// </summary>
public sealed record IrCode
{
    public const int DefaultCarrier = 38_000;
    private const int MaxDurations = 1023; // LIRCBUF_SIZE − 1, ungerade

    private static readonly (IrProtocol Protocol, string Name)[] Names =
    [
        (IrProtocol.Rc5, "rc5"), (IrProtocol.Rc5x20, "rc5x_20"), (IrProtocol.Rc5Sz, "rc5_sz"), (IrProtocol.Jvc, "jvc"),
        (IrProtocol.Sony12, "sony12"), (IrProtocol.Sony15, "sony15"), (IrProtocol.Sony20, "sony20"),
        (IrProtocol.Nec, "nec"), (IrProtocol.Necx, "necx"), (IrProtocol.Nec32, "nec32"), (IrProtocol.Sanyo, "sanyo"),
        (IrProtocol.Rc6_0, "rc6_0"), (IrProtocol.Rc6_6a20, "rc6_6a_20"), (IrProtocol.Rc6_6a24, "rc6_6a_24"),
        (IrProtocol.Rc6_6a32, "rc6_6a_32"), (IrProtocol.Rc6Mce, "rc6_mce"), (IrProtocol.Sharp, "sharp"), (IrProtocol.Xmp, "xmp"),
        (IrProtocol.Imon, "imon"), (IrProtocol.Rcmm12, "rc-mm-12"), (IrProtocol.Rcmm24, "rc-mm-24"), (IrProtocol.Rcmm32, "rc-mm-32"),
        (IrProtocol.XboxDvd, "xbox-dvd"),
    ];

    private IrCode()
    {
    }

    public IrProtocol? Protocol { get; private init; }

    public uint Scancode { get; private init; }

    /// <summary>Trägerfrequenz in Hz (nur Rohdaten; bei Protokollen setzt der Kernel sie selbst).</summary>
    public int Carrier { get; private init; } = DefaultCarrier;

    /// <summary>Puls, Pause, Puls … in µs (nur Rohdaten), immer eine ungerade Anzahl.</summary>
    public IReadOnlyList<int> Durations { get; private init; } = [];

    public bool IsRaw => Protocol is null;

    /// <summary>Sony-Geräte reagieren meist erst auf drei Wiederholungen des Rahmens.</summary>
    public int DefaultRepeats => Protocol is IrProtocol.Sony12 or IrProtocol.Sony15 or IrProtocol.Sony20 ? 3 : 1;

    public static IrCode FromScancode(IrProtocol protocol, uint scancode) => new() { Protocol = protocol, Scancode = scancode };

    /// <summary>Rohdaten; eine abschließende Pause wird weggelassen, der Kernel erwartet am Ende einen Puls.</summary>
    public static IrCode FromRaw(int carrier, IEnumerable<int> durations)
    {
        var list = durations.ToList();
        if (list.Count % 2 == 0 && list.Count > 0)
        {
            list.RemoveAt(list.Count - 1);
        }
        return new IrCode { Carrier = carrier, Durations = list };
    }

    public static string NameOf(IrProtocol protocol) => Names.First(n => n.Protocol == protocol).Name;

    public override string ToString() => Protocol is { } protocol
        ? $"{NameOf(protocol)}:0x{Scancode.ToString(Scancode > 0xFFFF ? "x8" : "x4", CultureInfo.InvariantCulture)}"
        : $"raw:{Carrier.ToString(CultureInfo.InvariantCulture)}:{string.Join(' ', Durations.Select(d => d.ToString(CultureInfo.InvariantCulture)))}";

    /// <summary>Kurzbeschreibung für die Oberfläche, z. B. „NEC 0x0408“ oder „Rohdaten, 67 Werte, 38 kHz“.</summary>
    public string Describe() => Protocol is { } protocol
        ? $"{NameOf(protocol).ToUpperInvariant()} 0x{Scancode.ToString("X", CultureInfo.InvariantCulture)}"
        : $"Rohdaten, {Durations.Count} Werte, {Carrier / 1000.0:0.#} kHz";

    public static IrCode Parse(string text) =>
        TryParse(text, out var code, out var error) ? code : throw new FormatException(error);

    /// <summary>Liest <c>nec:0x0408</c>, <c>raw:38000:9000 4500 …</c> oder einen Pronto-Code (<c>0000 006D …</c>).</summary>
    public static bool TryParse(string? text, out IrCode code, out string error)
    {
        code = null!;
        error = "";
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            error = "Code fehlt";
            return false;
        }
        if (trimmed.StartsWith("raw:", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseRaw(trimmed[4..], out code, out error);
        }
        if (trimmed.StartsWith("0000 ", StringComparison.Ordinal) || trimmed.StartsWith("0100 ", StringComparison.Ordinal))
        {
            return Pronto.TryParse(trimmed, out code, out error);
        }

        var colon = trimmed.IndexOf(':');
        if (colon <= 0)
        {
            error = "Unbekanntes Format. Erwartet z. B. nec:0x0408, raw:38000:9000 4500 … oder einen Pronto-Code (0000 006D …)";
            return false;
        }
        var name = trimmed[..colon].Trim();
        var match = Names.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        if (match.Name is null)
        {
            error = $"Unbekanntes Protokoll '{name}'. Möglich: {string.Join(", ", Names.Select(n => n.Name))}";
            return false;
        }
        var value = trimmed[(colon + 1)..].Trim();
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out var scancode))
        {
            error = $"Ungültiger Scancode '{value}'";
            return false;
        }
        code = FromScancode(match.Protocol, scancode);
        return true;
    }

    private static bool TryParseRaw(string text, out IrCode code, out string error)
    {
        code = null!;
        var colon = text.IndexOf(':');
        if (colon <= 0 || !int.TryParse(text[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out var carrier) || carrier is < 20_000 or > 500_000)
        {
            error = "Rohdaten: raw:<Träger in Hz>:<Puls Pause Puls …>, Träger zwischen 20000 und 500000";
            return false;
        }
        var durations = new List<int>();
        foreach (var part in text[(colon + 1)..].Split([' ', ',', '+', '-'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var duration) || duration is <= 0 or > 500_000)
            {
                error = $"Rohdaten: ungültige Länge '{part}'";
                return false;
            }
            durations.Add(duration);
        }
        if (durations.Count == 0 || durations.Count > MaxDurations)
        {
            error = $"Rohdaten: 1 bis {MaxDurations} Längen";
            return false;
        }
        code = FromRaw(carrier, durations);
        error = "";
        return true;
    }

    public bool Equals(IrCode? other) => other is not null && ToString() == other.ToString();

    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(ToString());
        return true;
    }
}
