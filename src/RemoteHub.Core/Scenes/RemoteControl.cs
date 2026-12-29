using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Scenes;

/// <summary>Taste ist in der aktiven Szene nicht belegt, oder es ist keine Szene aktiv.</summary>
public sealed class RemoteKeyNotAssignedException(string message) : Exception(message);

/// <summary>
/// Fernbedienung der aktiven Szene: ordnet logische Tasten (<see cref="RemoteKeys"/>) über die Tastenbelegung der Szene
/// einem Gerät und Befehl zu und schickt sie ab. Gilt für die virtuelle Fernbedienung und ab Phase 2 für physische.
/// Reihenfolge: einzeln belegte Taste, sonst das Gerät der Tastengruppe, sofern es den gleichnamigen Befehl kennt.
/// </summary>
public sealed class RemoteControl
{
    private readonly SceneService _scenes;
    private readonly SceneRunner _runner;
    private readonly DeviceManager _devices;
    private volatile SceneInfo? _cached;

    public RemoteControl(SceneService scenes, SceneRunner runner, DeviceManager devices)
    {
        _scenes = scenes;
        _runner = runner;
        _devices = devices;
        // Die aktive Szene wird pro Tastendruck gebraucht; nur nach Änderungen neu aus der Datenbank lesen
        scenes.ScenesChanged += () => _cached = null;
    }

    public async Task<RemoteLayout> GetLayoutAsync(CancellationToken ct)
    {
        if (await ActiveSceneAsync(ct) is not { } scene)
        {
            return RemoteLayout.Empty;
        }
        var keys = RemoteKeys.All.Select(k => Resolve(scene, k.Id)).OfType<RemoteKey>().ToList();
        var extras = (scene.Keys.Extras ?? [])
            .Select((extra, index) => (Extra: extra, Index: index, Device: Find(extra.DeviceId)))
            .Where(e => e.Device is not null)
            .Select(e => new RemoteExtraKey(e.Index, e.Extra.Label, e.Extra.DeviceId, e.Device!.Config.Name))
            .ToList();
        return new RemoteLayout(scene.Id, scene.Name, keys, extras);
    }

    /// <summary>Schickt eine logische Taste, z. B. „VolumeUp“, an das Gerät, das die aktive Szene dafür vorsieht.</summary>
    public async Task<RemoteKey> PressAsync(string key, CancellationToken ct)
    {
        var scene = await ActiveSceneAsync(ct) ?? throw new RemoteKeyNotAssignedException("Keine Szene aktiv");
        var target = Resolve(scene, key)
            ?? throw new RemoteKeyNotAssignedException($"Die Taste „{RemoteKeys.Find(key)?.Label ?? key}“ ist in der Szene „{scene.Name}“ nicht belegt");
        var device = _devices.Get(target.DeviceId);
        EnsureCommand(device, target.Command, $"Die Taste „{target.Label}“", scene);
        await device.SendCommandAsync(target.Command, ct);
        return target;
    }

    public async Task<RemoteExtraKey> PressExtraAsync(int index, CancellationToken ct)
    {
        var scene = await ActiveSceneAsync(ct) ?? throw new RemoteKeyNotAssignedException("Keine Szene aktiv");
        var extras = scene.Keys.Extras ?? [];
        if (index < 0 || index >= extras.Count || Find(extras[index].DeviceId) is not { } device)
        {
            throw new RemoteKeyNotAssignedException($"Die Szene „{scene.Name}“ hat keine Zusatztaste {index + 1}");
        }
        var extra = extras[index];
        EnsureCommand(device, extra.Command, $"Die Zusatztaste „{extra.Label}“", scene);
        await device.SendCommandAsync(extra.Command, ct);
        return new RemoteExtraKey(index, extra.Label, extra.DeviceId, device.Config.Name);
    }

    /// <summary>Zusatztaste der aktiven Szene über ihre Beschriftung (physische Fernbedienung), Groß-/Kleinschreibung egal.</summary>
    public async Task<RemoteExtraKey> PressExtraAsync(string label, CancellationToken ct)
    {
        var scene = await ActiveSceneAsync(ct) ?? throw new RemoteKeyNotAssignedException("Keine Szene aktiv");
        var extras = scene.Keys.Extras ?? [];
        var index = extras.ToList().FindIndex(e => string.Equals(e.Label.Trim(), label.Trim(), StringComparison.CurrentCultureIgnoreCase));
        if (index < 0)
        {
            throw new RemoteKeyNotAssignedException($"Die Szene „{scene.Name}“ hat keine Zusatztaste „{label}“");
        }
        return await PressExtraAsync(index, ct);
    }

    /// <summary>
    /// Taste einer Tastatur (<see cref="KeyboardKeys"/>) unverändert an das Gerät, das die aktive Szene für die Tastatur
    /// vorsieht (physische Fernbedienung). Liefert den Namen des Geräts.
    /// </summary>
    public async Task<string> PressKeyboardAsync(string button, KeyboardModifiers modifiers, CancellationToken ct)
    {
        var usage = KeyboardKeys.Usage(button) ?? throw new RemoteKeyNotAssignedException($"{button} ist keine Taste einer Tastatur");
        var scene = await ActiveSceneAsync(ct) ?? throw new RemoteKeyNotAssignedException("Keine Szene aktiv");
        if (scene.Keys.Keyboard is not { } deviceId || Find(deviceId) is not { } device)
        {
            throw new RemoteKeyNotAssignedException($"Taste nicht belegt, die Szene „{scene.Name}“ hat kein Gerät für die Tastatur");
        }
        await device.SendKeyAsync(usage, modifiers, ct);
        return device.Config.Name;
    }

    private RemoteKey? Resolve(SceneInfo scene, string key)
    {
        if (RemoteKeys.Find(key) is not { } logical)
        {
            return null;
        }
        if (scene.Keys.Overrides?.FirstOrDefault(o => o.Key == logical.Id) is { } binding)
        {
            return Find(binding.DeviceId) is { } device
                ? new RemoteKey(logical.Id, logical.Label, device.Config.Id, device.Config.Name, binding.Command)
                : null;
        }
        if (RemoteKeys.GroupOf(logical.Id) is not { } group
            || scene.Keys.Groups?.TryGetValue(group.Id, out var deviceId) != true
            || Find(deviceId) is not { } target)
        {
            return null;
        }
        var command = target.Capabilities.Commands.FirstOrDefault(c => string.Equals(c.Id, logical.Id, StringComparison.OrdinalIgnoreCase));
        return command is null ? null : new RemoteKey(logical.Id, logical.Label, deviceId, target.Config.Name, command.Id);
    }

    /// <summary>
    /// Zeigt die Szene auf einen Befehl, den das Gerät nicht mehr kennt (z. B. nach geänderten Tasten der
    /// Bluetooth-Tastatur), sagen, wo es zu ändern ist. Läuft das Gerät nicht, meldet das der Aufruf selbst.
    /// </summary>
    private static void EnsureCommand(ManagedDevice device, string command, string what, SceneInfo scene)
    {
        if (device.Instance is not null
            && !device.Capabilities.Commands.Any(c => string.Equals(c.Id, command, StringComparison.OrdinalIgnoreCase)))
        {
            throw new RemoteKeyNotAssignedException(
                $"{what} der Szene „{scene.Name}“ ist auf „{command}“ gelegt, das kennt {device.Config.Name} nicht mehr. Bitte die Szene anpassen.");
        }
    }

    private ManagedDevice? Find(int deviceId) => _devices.Devices.FirstOrDefault(d => d.Config.Id == deviceId);

    private async Task<SceneInfo?> ActiveSceneAsync(CancellationToken ct)
    {
        if (_runner.Status.ActiveSceneId is not { } id)
        {
            return null;
        }
        if (_cached is { } cached && cached.Id == id)
        {
            return cached;
        }
        try
        {
            return _cached = await _scenes.GetAsync(id, ct);
        }
        catch (SceneNotFoundException)
        {
            return null;
        }
    }
}
