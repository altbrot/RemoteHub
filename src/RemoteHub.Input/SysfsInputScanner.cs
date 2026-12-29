using System.Globalization;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Input;

/// <summary>
/// Liest die Eingabegeräte aus dem Sysfs: <c>/sys/class/input/eventN/device/</c> mit <c>name</c>, <c>phys</c>,
/// <c>uniq</c>, <c>id/bustype|vendor|product</c> (hexadezimal) und <c>capabilities/ev</c> (Bitmaske der Ereignisarten).
/// </summary>
internal static class SysfsInputScanner
{
    private const int EvKeyBit = 1;

    public static IReadOnlyList<InputDeviceInfo> Scan(string sysRoot, string devRoot)
    {
        if (!Directory.Exists(sysRoot))
        {
            return [];
        }
        var devices = new List<(int Number, InputDeviceInfo Info)>();
        // Die Einträge sind symbolische Verweise auf Verzeichnisse, deshalb nicht EnumerateDirectories
        foreach (var entry in Directory.EnumerateFileSystemEntries(sysRoot, "event*"))
        {
            var name = Path.GetFileName(entry);
            if (!int.TryParse(name.AsSpan("event".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                continue;
            }
            var device = Path.Combine(entry, "device");
            try
            {
                devices.Add((number, new InputDeviceInfo(
                    Path.Combine(devRoot, name),
                    Read(device, "name").Trim(),
                    Hex16(Read(device, "id/bustype")),
                    Hex16(Read(device, "id/vendor")),
                    Hex16(Read(device, "id/product")),
                    ReadOptional(device, "phys").Trim(),
                    ReadOptional(device, "uniq").Trim(),
                    HasKeys(ReadOptional(device, "capabilities/ev")))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gerät wurde gerade entfernt oder ist (noch) nicht lesbar
            }
        }
        return [.. devices.OrderBy(d => d.Number).Select(d => d.Info)];
    }

    private static string Read(string directory, string file) => File.ReadAllText(Path.Combine(directory, file));

    private static string ReadOptional(string directory, string file)
    {
        var path = Path.Combine(directory, file);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static ushort Hex16(string text) =>
        ushort.TryParse(text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? value : (ushort)0;

    /// <summary>Bitmaske als Hexzahl; die Ereignisarten passen in ein Wort (EV_MAX = 0x1f).</summary>
    private static bool HasKeys(string mask) =>
        ulong.TryParse(mask.Trim().Split(' ')[^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bits)
        && (bits & (1UL << EvKeyBit)) != 0;
}
