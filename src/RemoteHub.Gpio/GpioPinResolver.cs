using System.Globalization;
using System.Text.RegularExpressions;

namespace RemoteHub.Gpio;

/// <summary>
/// Findet Chip und Leitung zu einem Pin aus der Konfiguration:
/// <list type="number">
/// <item><c>gpiochip0:198</c> oder <c>1c20800.pinctrl:198</c>: Chip (Name oder Label) und Nummer.</item>
/// <item>Name der Leitung, wie ihn der Kernel meldet (<c>gpioinfo</c>).</item>
/// <item>Allwinner-Schreibweise <c>PG6</c>: 32 Leitungen pro Bank; A–K auf dem Haupt-Controller (dem pinctrl-Chip mit den
/// meisten Leitungen), L–N auf dem R-Controller (dem mit den wenigsten). Beim H3: PG6 = gpiochip0 Leitung 198,
/// PL11 = gpiochip1 Leitung 11. Der Kernel benennt die Leitungen bei Allwinner meist nicht, deshalb dieser Weg.</item>
/// </list>
/// </summary>
internal static partial class GpioPinResolver
{
    public const int LinesPerBank = 32;

    public static (GpioChipInfo Chip, int Offset) Resolve(
        string pin,
        IReadOnlyList<GpioChipInfo> chips,
        Func<GpioChipInfo, IReadOnlyList<string>> lineNames)
    {
        pin = pin.Trim();
        if (pin.Length == 0)
        {
            throw new GpioException("Pin fehlt");
        }

        var explicitPin = ExplicitPin().Match(pin);
        if (explicitPin.Success)
        {
            var chipName = explicitPin.Groups["chip"].Value;
            var chip = chips.FirstOrDefault(c => string.Equals(c.Name, chipName, StringComparison.OrdinalIgnoreCase)
                                                 || string.Equals(c.Label, chipName, StringComparison.OrdinalIgnoreCase))
                ?? throw new GpioException($"{pin}: Chip {chipName} nicht gefunden (vorhanden: {Describe(chips)})");
            return Checked(pin, chip, int.Parse(explicitPin.Groups["offset"].Value, CultureInfo.InvariantCulture));
        }

        foreach (var chip in chips)
        {
            var names = lineNames(chip);
            for (var i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], pin, StringComparison.OrdinalIgnoreCase))
                {
                    return (chip, i);
                }
            }
        }

        var sunxi = SunxiPin().Match(pin);
        if (sunxi.Success)
        {
            var bank = char.ToUpperInvariant(sunxi.Groups["bank"].Value[0]);
            var number = int.Parse(sunxi.Groups["number"].Value, CultureInfo.InvariantCulture);
            if (number >= LinesPerBank)
            {
                throw new GpioException($"{pin}: höchstens {LinesPerBank - 1} pro Bank");
            }
            var pinctrl = chips.Where(c => c.Label.EndsWith("pinctrl", StringComparison.OrdinalIgnoreCase)).ToList();
            if (pinctrl.Count == 0)
            {
                throw new GpioException($"{pin}: kein Allwinner-Pin-Controller (vorhanden: {Describe(chips)})");
            }
            if (bank < 'L')
            {
                var main = pinctrl.MaxBy(c => c.Lines)!;
                return Checked(pin, main, (bank - 'A') * LinesPerBank + number);
            }
            if (pinctrl.Count < 2)
            {
                throw new GpioException($"{pin}: kein R-Controller für die Bänke ab L (vorhanden: {Describe(chips)})");
            }
            var r = pinctrl.MinBy(c => c.Lines)!;
            return Checked(pin, r, (bank - 'L') * LinesPerBank + number);
        }

        throw new GpioException($"{pin}: unbekannter Pin. Möglich: PG6, ein Leitungsname oder gpiochip0:198");
    }

    private static (GpioChipInfo, int) Checked(string pin, GpioChipInfo chip, int offset) =>
        offset < chip.Lines
            ? (chip, offset)
            : throw new GpioException($"{pin}: {chip.Name} hat nur {chip.Lines} Leitungen");

    private static string Describe(IReadOnlyList<GpioChipInfo> chips) =>
        chips.Count == 0 ? "keine" : string.Join(", ", chips.Select(c => $"{c.Name} {c.Label} ({c.Lines})"));

    [GeneratedRegex(@"^(?<chip>[^:\s]+):(?<offset>\d+)$")]
    private static partial Regex ExplicitPin();

    [GeneratedRegex(@"^P(?<bank>[A-N])(?<number>\d{1,2})$", RegexOptions.IgnoreCase)]
    private static partial Regex SunxiPin();
}
