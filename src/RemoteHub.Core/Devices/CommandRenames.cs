using RemoteHub.Contracts;

namespace RemoteHub.Core.Devices;

/// <summary>
/// Befehle, die nach geänderten Einstellungen eine neue Kennung, aber dieselbe Beschriftung haben. Beispiel
/// Bluetooth-Tastatur: aus „c=Kontextmenü“ wird „h=Kontextmenü“, also aus <c>Key_c</c> <c>Key_h</c>.
/// Szenen und Fernbedienungen folgen solchen Umbenennungen, sonst zeigten sie auf einen Befehl, den es nicht mehr gibt.
/// </summary>
public static class CommandRenames
{
    /// <summary>Alte Kennung → neue Kennung. Nur eindeutige Paare; Beschriftung ohne Rücksicht auf Groß-/Kleinschreibung.</summary>
    public static IReadOnlyDictionary<string, string> Find(IReadOnlyList<DeviceCommand> before, IReadOnlyList<DeviceCommand> after)
    {
        var removed = before.Where(b => !after.Any(a => SameId(a, b))).ToList();
        var added = after.Where(a => !before.Any(b => SameId(a, b))).ToList();
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in removed)
        {
            // Zwei alte oder zwei neue Befehle mit derselben Beschriftung: offen, was gemeint ist, also nichts ändern
            var matches = added.Where(a => SameLabel(a, old)).ToList();
            if (matches.Count == 1 && removed.Count(r => SameLabel(r, old)) == 1)
            {
                renames[old.Id] = matches[0].Id;
            }
        }
        return renames;
    }

    private static bool SameId(DeviceCommand a, DeviceCommand b) => string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);

    private static bool SameLabel(DeviceCommand a, DeviceCommand b) =>
        string.Equals(a.Label.Trim(), b.Label.Trim(), StringComparison.CurrentCultureIgnoreCase);
}
