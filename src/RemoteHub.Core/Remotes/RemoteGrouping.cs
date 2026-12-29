using System.Globalization;

namespace RemoteHub.Core.Remotes;

/// <summary>Mehrere Eingabegeräte, die zu einer Fernbedienung gehören.</summary>
public sealed record InputGroup(string Identity, string Name, string Bus, IReadOnlyList<InputDeviceInfo> Devices);

/// <summary>
/// Fasst Eingabegeräte zu Fernbedienungen zusammen. Ein Dongle meldet sich als mehrere Geräte (Tastatur, Maus,
/// Medientasten), alle mit derselben Hersteller- und Produkt-ID. Die Kennung hängt nicht vom USB-Anschluss ab,
/// damit die Fernbedienung nach dem Umstecken wiedererkannt wird. Zwei gleiche Dongles gelten als eine Fernbedienung.
/// </summary>
public static class RemoteGrouping
{
    public const ushort BusUsb = 0x03;
    public const ushort BusBluetooth = 0x05;

    /// <summary>Nur USB und Bluetooth; IR-Empfänger, Tasten am Board u. Ä. sind keine Fernbedienungen.</summary>
    public static bool IsRemoteBus(ushort bus) => bus is BusUsb or BusBluetooth;

    /// <summary>z. B. „usb:1997:2433“; bei Bluetooth mit Adresse, z. B. „bluetooth:046d:b342:aa:bb:cc:dd:ee:ff“.</summary>
    public static string Identity(InputDeviceInfo device)
    {
        var bus = device.Bus switch
        {
            BusUsb => "usb",
            BusBluetooth => "bluetooth",
            _ => "bus" + device.Bus.ToString("x2", CultureInfo.InvariantCulture),
        };
        var identity = string.Create(CultureInfo.InvariantCulture, $"{bus}:{device.Vendor:x4}:{device.Product:x4}");
        return string.IsNullOrWhiteSpace(device.Uniq) ? identity : $"{identity}:{device.Uniq.Trim().ToLowerInvariant()}";
    }

    public static string BusLabel(ushort bus) => bus switch
    {
        BusUsb => "USB",
        BusBluetooth => "Bluetooth",
        _ => "Bus " + bus.ToString("x2", CultureInfo.InvariantCulture),
    };

    /// <summary>Fernbedienungen aus den Eingabegeräten: nur USB und Bluetooth, nur mit Tasten.</summary>
    public static IReadOnlyList<InputGroup> Group(IEnumerable<InputDeviceInfo> devices) =>
        devices
            .Where(d => IsRemoteBus(d.Bus))
            .GroupBy(Identity)
            .Where(g => g.Any(d => d.HasKeys))
            .Select(g =>
            {
                var members = g.OrderBy(d => d.Node, StringComparer.Ordinal).ToList();
                return new InputGroup(g.Key, Name(members), BusLabel(members[0].Bus), members);
            })
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Der kürzeste Name, z. B. „AirMouse“ aus „AirMouse“, „AirMouse System Control“, „AirMouse Consumer Control“.</summary>
    private static string Name(IReadOnlyList<InputDeviceInfo> devices) =>
        devices.Select(d => d.Name.Trim()).Where(n => n.Length > 0).OrderBy(n => n.Length).FirstOrDefault()
            ?? string.Create(CultureInfo.InvariantCulture, $"Fernbedienung {devices[0].Vendor:x4}:{devices[0].Product:x4}");
}
