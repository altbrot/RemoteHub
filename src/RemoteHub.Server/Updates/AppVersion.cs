using System.Globalization;
using System.Reflection;

namespace RemoteHub.Server.Updates;

/// <summary>Versionen nach Semantic Versioning: <c>1.2.3</c>, <c>1.2.3-rc.1</c>; Build-Angaben nach „+“ zählen nicht.</summary>
public static class AppVersion
{
    /// <summary>Wie gebaut, z. B. „0.2.0+b496e198e7…“ (die Pipeline setzt <c>-p:Version</c>).</summary>
    public static string Informational { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>Ohne Build-Angabe, z. B. „0.2.0“.</summary>
    public static string Current { get; } = Informational.Split('+')[0];

    /// <summary>Zum Anzeigen: Commit auf 7 Zeichen gekürzt, z. B. „0.2.0+b496e19“.</summary>
    public static string Display { get; } =
        Informational.Split('+') is [var number, { Length: > 7 } commit]
            // Eigene Builds tragen den Commit schon in der Version (0.2.0-b496e19)
            ? number.Contains(commit[..7], StringComparison.Ordinal) ? number : $"{number}+{commit[..7]}"
            : Informational;

    /// <summary>Nur Ziffern, Buchstaben und <c>.-+</c>; landet als Verzeichnisname auf dem Pi.</summary>
    public static bool IsValid(string? version) =>
        !string.IsNullOrEmpty(version) && version.Length <= 64 && char.IsAsciiDigit(version[0])
        && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+');

    /// <summary>Negativ, wenn <paramref name="a"/> älter ist als <paramref name="b"/>. Ein führendes „v“ wird ignoriert.</summary>
    public static int Compare(string a, string b)
    {
        var (coreA, preA) = Split(a);
        var (coreB, preB) = Split(b);
        for (var i = 0; i < 3; i++)
        {
            var c = coreA[i].CompareTo(coreB[i]);
            if (c != 0)
            {
                return c;
            }
        }
        // 1.0.0-rc.1 < 1.0.0
        if (preA.Length == 0 && preB.Length == 0)
        {
            return 0;
        }
        if (preA.Length == 0)
        {
            return 1;
        }
        if (preB.Length == 0)
        {
            return -1;
        }
        for (var i = 0; i < Math.Min(preA.Length, preB.Length); i++)
        {
            var numA = long.TryParse(preA[i], NumberStyles.None, CultureInfo.InvariantCulture, out var na);
            var numB = long.TryParse(preB[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nb);
            var c = (numA, numB) switch
            {
                (true, true) => na.CompareTo(nb),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(preA[i], preB[i]),
            };
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }
        return preA.Length.CompareTo(preB.Length);
    }

    private static (long[] Core, string[] Pre) Split(string version)
    {
        var v = version.Trim().TrimStart('v', 'V').Split('+')[0];
        var dash = v.IndexOf('-');
        var core = dash < 0 ? v : v[..dash];
        var pre = dash < 0 ? [] : v[(dash + 1)..].Split('.');
        var parts = core.Split('.');
        var numbers = new long[3];
        for (var i = 0; i < 3 && i < parts.Length; i++)
        {
            long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]);
        }
        return (numbers, pre);
    }
}
