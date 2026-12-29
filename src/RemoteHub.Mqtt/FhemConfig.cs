using System.Text;
using System.Text.RegularExpressions;

namespace RemoteHub.Mqtt;

/// <summary>
/// FHEM-Befehle für FHEMWEB „Raw definition“: ein MQTT2_DEVICE für den Hub (Szenen, Ereignisse der Fernbedienungen)
/// und eines pro Gerät (Lesewerte und setList). Mit <c>defmod</c>, damit sich der Text nach Änderungen erneut
/// einfügen lässt.
/// </summary>
/// <remarks>
/// Das Gerät des Hubs hat die Client-ID als CID und <c>autocreate 0</c>: FHEMs MQTT2_SERVER legt dann für Topics,
/// die keines der Geräte annimmt (z. B. die Discovery für Home Assistant oder ein neues Gerät des Hubs), kein
/// weiteres Gerät an. Es heißt wie das, das FHEM beim ersten Verbinden selbst anlegt (MQTT2_&lt;CID&gt;), und
/// ersetzt es so. In setList hängt FHEM das Argument an den Befehl an; Auswahllisten vertragen keine Leerzeichen,
/// Kommas und Doppelpunkte, deshalb stehen sie dort als „_“ (der Hub nimmt beide Schreibweisen an).
/// Zeilen mit „\“ am Ende setzt FHEMWEB mit der nächsten fort (mehrzeilige Attribute).
/// </remarks>
public static partial class FhemConfig
{
    public const string Room = "RemoteHub";

    public static string Generate(MqttTopics topics, HubSnapshot hub)
    {
        var text = new StringBuilder();
        var cid = Cid(topics.ClientId);
        var hubDevice = $"MQTT2_{cid}";
        var baseName = topics.Prefix == Contracts.MqttSettings.DefaultPrefix ? "RemoteHub" : MqttTopics.FhemName(topics.Prefix);

        // Der Hub
        Line(text, $"defmod {hubDevice} MQTT2_DEVICE {cid}");
        Attr(text, hubDevice, "alias", baseName);
        Attr(text, hubDevice, "room", Room);
        Attr(text, hubDevice, "autocreate", "0");
        var readings = new List<string>
        {
            $"{topics.Status}:.* status",
            $"{topics.Version}:.* version",
            $"{topics.Scene}:.* scene",
            $"{topics.SceneRunning}:.* running",
            $"{topics.Error}:.* error",
        };
        var remoteNames = UniqueNames(hub.Remotes.Select(r => (r.Id, r.Name)));
        readings.AddRange(hub.Remotes.Select(r => $"{topics.RemoteEvent(r.Id)}:.* event_{remoteNames[r.Id]}"));
        Attr(text, hubDevice, "readingList", readings);
        var scenes = string.Join(",", hub.Scenes.Select(s => MqttTopics.ListValue(s.Name)).Append(MqttTopics.Off).Distinct(StringComparer.OrdinalIgnoreCase));
        Attr(text, hubDevice, "setList", [
            $"scene:{scenes} {topics.SceneSet}",
            $"allOff:noArg {topics.SceneSet} {MqttTopics.Off}",
        ]);
        Attr(text, hubDevice, "stateFormat", "scene");
        Attr(text, hubDevice, "webCmd", "scene:allOff");

        // Die Geräte
        var deviceNames = UniqueNames(hub.Devices.Select(d => (d.Id, d.Name)));
        foreach (var device in hub.Devices)
        {
            var name = $"{baseName}_{deviceNames[device.Id]}";
            text.Append('\n');
            Line(text, $"defmod {name} MQTT2_DEVICE");
            Attr(text, name, "alias", device.Name);
            Attr(text, name, "room", Room);
            Attr(text, name, "readingList", device.StateValues().Keys.Select(key => $"{topics.Device(device.Id, key)}:.* {key}").ToList());

            var sets = new List<string>();
            if (device.HasPower)
            {
                sets.Add($"on:noArg {topics.DeviceSet(device.Id, "power")} {MqttTopics.On}");
                sets.Add($"off:noArg {topics.DeviceSet(device.Id, "power")} {MqttTopics.Off}");
            }
            if (device.HasInputs)
            {
                sets.Add($"input:{List(device.Capabilities.Inputs.Select(i => i.Id))} {topics.DeviceSet(device.Id, "input")}");
            }
            if (device.Capabilities.Volume is { } volume)
            {
                var fractional = volume.Step != decimal.Truncate(volume.Step);
                var slider = $"slider,{MqttTopics.Number(volume.Min)},{MqttTopics.Number(volume.Step)},{MqttTopics.Number(volume.Max)}{(fractional ? ",1" : "")}";
                sets.Add($"volume:{slider} {topics.DeviceSet(device.Id, "volume")}");
            }
            if (device.HasMute)
            {
                sets.Add($"mute:on,off {topics.DeviceSet(device.Id, "muted")}");
            }
            if (device.Capabilities.Commands.Count > 0)
            {
                sets.Add($"command:{List(device.Capabilities.Commands.Select(c => c.Id))} {topics.DeviceSet(device.Id, "command")}");
            }
            if (sets.Count > 0)
            {
                Attr(text, name, "setList", sets);
            }
            Attr(text, name, "stateFormat", device.HasPower ? "power" : "connection");
            if (device.HasPower)
            {
                Attr(text, name, "webCmd", "on:off");
            }
        }
        return text.ToString();
    }

    /// <summary>CID, wie FHEMs MQTT2_SERVER sie aus der Client-ID bildet.</summary>
    public static string Cid(string clientId) => CidInvalid().Replace(clientId, "_");

    private static string List(IEnumerable<string> values) =>
        string.Join(",", values.Select(MqttTopics.ListValue).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Namen für FHEM, bei Gleichstand mit der Kennung ergänzt.</summary>
    private static Dictionary<int, string> UniqueNames(IEnumerable<(int Id, string Name)> items)
    {
        var list = items.Select(i => (i.Id, Name: MqttTopics.FhemName(i.Name))).ToList();
        var duplicates = list.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return list.ToDictionary(
            i => i.Id,
            i => i.Name.Length == 0 ? i.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : duplicates.Contains(i.Name) ? $"{i.Name}_{i.Id}" : i.Name);
    }

    private static void Attr(StringBuilder text, string device, string attribute, string value) =>
        Line(text, $"attr {device} {attribute} {value}");

    /// <summary>Mehrzeiliges Attribut: jede Zeile außer der letzten endet mit „\“.</summary>
    private static void Attr(StringBuilder text, string device, string attribute, IReadOnlyList<string> lines) =>
        Line(text, $"attr {device} {attribute} {string.Join("\\\n", lines)}");

    // FHEM trennt Befehle an „;“, ein einzelnes muss doppelt stehen
    private static void Line(StringBuilder text, string line) => text.Append(line.Replace(";", ";;")).Append('\n');

    [GeneratedRegex("[^A-Za-z0-9._]")]
    private static partial Regex CidInvalid();
}
