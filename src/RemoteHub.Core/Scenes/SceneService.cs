using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Scenes;

public sealed class SceneNotFoundException(int id) : Exception($"Szene {id} gibt es nicht")
{
    public int SceneId { get; } = id;
}

/// <summary>Szenen anlegen, ändern und löschen. Prüft die Eingaben gegen die vorhandenen Geräte.</summary>
public sealed class SceneService(
    IDbContextFactory<RemoteHubDb> dbFactory,
    DeviceManager devices,
    SceneRunner runner)
{
    public const int MaxNameLength = 100;
    private const int MaxDevices = 50;
    private const int MaxSteps = 50;
    private const int MaxDelayMs = 60_000;
    private const int MaxTextLength = 200;
    private const int MaxKeyBindings = 100;
    private const int MaxExtraKeys = 30;
    private const int MaxExtraLabelLength = 30;

    /// <summary>Szenen wurden angelegt, geändert oder gelöscht.</summary>
    public event Action? ScenesChanged;

    /// <summary>Alle Szenen wurden ersetzt („Einstellungen laden“).</summary>
    internal void OnRestored() => ScenesChanged?.Invoke();

    public async Task<IReadOnlyList<SceneInfo>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var scenes = await db.Scenes.AsNoTracking().ToListAsync(ct);
        return scenes
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToInfo)
            .ToList();
    }

    public async Task<SceneInfo> GetAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return ToInfo(await db.Scenes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new SceneNotFoundException(id));
    }

    public async Task<SceneInfo> CreateAsync(SceneRequest request, CancellationToken ct)
    {
        var (name, icon, sceneDevices, steps, keys) = Validate(request);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await EnsureUniqueNameAsync(db, name, exceptId: null, ct);
        var entity = new SceneEntity
        {
            Name = name,
            Icon = icon,
            Devices = sceneDevices,
            Steps = steps,
            Keys = keys,
            SortOrder = (await db.Scenes.MaxAsync(s => (int?)s.SortOrder, ct) ?? 0) + 1,
        };
        db.Scenes.Add(entity);
        await SaveAsync(db, ct);
        ScenesChanged?.Invoke();
        return ToInfo(entity);
    }

    public async Task<SceneInfo> UpdateAsync(int id, SceneRequest request, CancellationToken ct)
    {
        var (name, icon, sceneDevices, steps, keys) = Validate(request);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.Scenes.FindAsync([id], ct) ?? throw new SceneNotFoundException(id);
        await EnsureUniqueNameAsync(db, name, exceptId: id, ct);
        entity.Name = name;
        entity.Icon = icon;
        entity.Devices = sceneDevices;
        entity.Steps = steps;
        entity.Keys = keys;
        await SaveAsync(db, ct);
        ScenesChanged?.Invoke();
        return ToInfo(entity);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Scenes.Where(s => s.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            throw new SceneNotFoundException(id);
        }
        await runner.OnSceneDeletedAsync(id, ct);
        ScenesChanged?.Invoke();
    }

    /// <summary>
    /// Verweise auf umbenannte Befehle eines Geräts umstellen (Schritte, einzeln belegte Tasten, Zusatztasten).
    /// Liefert die Namen der geänderten Szenen.
    /// </summary>
    public async Task<IReadOnlyList<string>> RenameCommandsAsync(int deviceId, IReadOnlyDictionary<string, string> renames, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var changed = new List<string>();
        foreach (var scene in await db.Scenes.ToListAsync(ct))
        {
            var renamed = false;
            string Rename(int? device, string command)
            {
                if (device == deviceId && renames.TryGetValue(command, out var to))
                {
                    renamed = true;
                    return to;
                }
                return command;
            }

            var steps = scene.Steps
                .Select(s => s is { Kind: SceneStepKind.Command, Command: { } command } ? s with { Command = Rename(s.DeviceId, command) } : s)
                .ToList();
            var keys = scene.Keys with
            {
                Overrides = scene.Keys.Overrides?.Select(o => o with { Command = Rename(o.DeviceId, o.Command) }).ToList(),
                Extras = scene.Keys.Extras?.Select(e => e with { Command = Rename(e.DeviceId, e.Command) }).ToList(),
            };
            if (renamed)
            {
                scene.Steps = steps;
                scene.Keys = keys;
                changed.Add(scene.Name);
            }
        }
        if (changed.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            ScenesChanged?.Invoke();
        }
        return changed;
    }

    private static SceneInfo ToInfo(SceneEntity entity) =>
        new(entity.Id, entity.Name, entity.Icon, entity.Devices, entity.Steps, entity.Keys);

    /// <summary>
    /// Prüft Name, Symbol, Geräte und Schritte. Eingänge werden nicht gegen die Liste des Geräts geprüft: Manche Geräte
    /// kennen sie erst nach dem Verbinden (z. B. die Apps des LG), die Szene soll sich trotzdem bearbeiten lassen.
    /// </summary>
    private (string Name, string Icon, List<SceneDevice> Devices, List<SceneStep> Steps, SceneKeys Keys) Validate(SceneRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[field] = [message];

        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0)
        {
            Error(nameof(SceneRequest.Name), "Name fehlt");
        }
        else if (name.Length > MaxNameLength)
        {
            Error(nameof(SceneRequest.Name), $"Name ist länger als {MaxNameLength} Zeichen");
        }

        var icon = string.IsNullOrWhiteSpace(request.Icon) ? SceneIcons.Default : request.Icon.Trim();
        if (!SceneIcons.All.Contains(icon))
        {
            Error(nameof(SceneRequest.Icon), $"Unbekanntes Symbol '{icon}'");
        }

        var known = devices.Devices.ToDictionary(d => d.Config.Id);
        var sceneDevices = new List<SceneDevice>();
        var requested = request.Devices ?? [];
        if (requested.Count > MaxDevices)
        {
            Error(nameof(SceneRequest.Devices), $"Höchstens {MaxDevices} Geräte");
        }
        for (var i = 0; i < Math.Min(requested.Count, MaxDevices); i++)
        {
            var item = requested[i];
            var field = $"Devices[{i}]";
            if (!known.TryGetValue(item.DeviceId, out var device))
            {
                Error(field, $"Gerät {item.DeviceId} gibt es nicht");
                continue;
            }
            if (sceneDevices.Any(d => d.DeviceId == item.DeviceId))
            {
                Error(field, $"{device.Config.Name} ist doppelt eingetragen");
                continue;
            }
            var input = string.IsNullOrWhiteSpace(item.Input) ? null : item.Input.Trim();
            if (input?.Length > MaxTextLength)
            {
                Error($"{field}.Input", $"Eingang ist länger als {MaxTextLength} Zeichen");
            }
            if (item.Volume is { } volume && device.Capabilities.Volume is { } range && (volume < range.Min || volume > range.Max))
            {
                Error($"{field}.Volume", $"Lautstärke von {device.Config.Name} muss zwischen {range.Min} und {range.Max} liegen");
            }
            else if (item.Volume is < 0)
            {
                Error($"{field}.Volume", "Lautstärke darf nicht negativ sein");
            }
            sceneDevices.Add(new SceneDevice(item.DeviceId, input, item.Volume));
        }

        var steps = new List<SceneStep>();
        var requestedSteps = request.Steps ?? [];
        if (requestedSteps.Count > MaxSteps)
        {
            Error(nameof(SceneRequest.Steps), $"Höchstens {MaxSteps} Schritte");
        }
        for (var i = 0; i < Math.Min(requestedSteps.Count, MaxSteps); i++)
        {
            var step = requestedSteps[i];
            var field = $"Steps[{i}]";
            switch (step.Kind)
            {
                case SceneStepKind.Delay when step.DelayMs is >= 0 and <= MaxDelayMs:
                    steps.Add(new SceneStep(SceneStepKind.Delay, DelayMs: step.DelayMs));
                    break;
                case SceneStepKind.Delay:
                    Error(field, $"Wartezeit zwischen 0 und {MaxDelayMs / 1000} Sekunden");
                    break;
                case SceneStepKind.Command:
                    var command = step.Command?.Trim() ?? "";
                    if (step.DeviceId is not { } deviceId || !known.TryGetValue(deviceId, out var device))
                    {
                        Error(field, "Gerät fehlt oder gibt es nicht");
                    }
                    else if (command.Length == 0)
                    {
                        Error(field, "Befehl fehlt");
                    }
                    else if (CanonicalCommand(device, command) is { } canonical)
                    {
                        steps.Add(new SceneStep(SceneStepKind.Command, deviceId, canonical));
                    }
                    else
                    {
                        Error(field, $"{device.Config.Name} kennt den Befehl '{command}' nicht");
                    }
                    break;
                default:
                    Error(field, "Unbekannte Art von Schritt");
                    break;
            }
        }

        var keys = ValidateKeys(request.Keys ?? SceneKeys.Empty, known, Error);

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
        return (name, icon, sceneDevices, steps, keys);
    }

    /// <summary>
    /// Gruppen und Tasten müssen bekannt sein, Geräte vorhanden, Befehle dem Gerät bekannt. Gespeichert werden die
    /// Kennungen in der Schreibweise von <see cref="RemoteKeys"/> und des Geräts.
    /// </summary>
    private static SceneKeys ValidateKeys(SceneKeys keys, Dictionary<int, ManagedDevice> known, Action<string, string> error)
    {
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (groupId, deviceId) in keys.Groups ?? new Dictionary<string, int>())
        {
            var field = $"Keys.Groups.{groupId}";
            var group = RemoteKeys.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase));
            if (group is null)
            {
                error(field, $"Unbekannte Tastengruppe '{groupId}'");
            }
            else if (!known.ContainsKey(deviceId))
            {
                error(field, $"Gerät {deviceId} gibt es nicht");
            }
            else
            {
                groups[group.Id] = deviceId;
            }
        }

        var overrides = new List<SceneKeyBinding>();
        var requested = keys.Overrides ?? [];
        if (requested.Count > MaxKeyBindings)
        {
            error("Keys.Overrides", $"Höchstens {MaxKeyBindings} einzeln belegte Tasten");
        }
        for (var i = 0; i < Math.Min(requested.Count, MaxKeyBindings); i++)
        {
            var binding = requested[i];
            var field = $"Keys.Overrides[{i}]";
            var key = RemoteKeys.Find(binding.Key ?? "");
            if (key is null)
            {
                error(field, $"Unbekannte Taste '{binding.Key}'");
            }
            else if (overrides.Any(o => o.Key == key.Id))
            {
                error(field, $"Taste „{key.Label}“ ist doppelt belegt");
            }
            else if (BindingTarget(binding.DeviceId, binding.Command, known, out var command) is { } problem)
            {
                error(field, problem);
            }
            else
            {
                overrides.Add(new SceneKeyBinding(key.Id, binding.DeviceId, command));
            }
        }

        var extras = new List<SceneExtraKey>();
        var requestedExtras = keys.Extras ?? [];
        if (requestedExtras.Count > MaxExtraKeys)
        {
            error("Keys.Extras", $"Höchstens {MaxExtraKeys} Zusatztasten");
        }
        for (var i = 0; i < Math.Min(requestedExtras.Count, MaxExtraKeys); i++)
        {
            var extra = requestedExtras[i];
            var field = $"Keys.Extras[{i}]";
            var label = extra.Label?.Trim() ?? "";
            if (label.Length == 0)
            {
                error(field, "Beschriftung fehlt");
            }
            else if (label.Length > MaxExtraLabelLength)
            {
                error(field, $"Beschriftung ist länger als {MaxExtraLabelLength} Zeichen");
            }
            else if (BindingTarget(extra.DeviceId, extra.Command, known, out var command) is { } problem)
            {
                error(field, problem);
            }
            else
            {
                extras.Add(new SceneExtraKey(label, extra.DeviceId, command));
            }
        }
        int? keyboard = null;
        if (keys.Keyboard is { } keyboardId)
        {
            if (!known.TryGetValue(keyboardId, out var device))
            {
                error("Keys.Keyboard", $"Gerät {keyboardId} gibt es nicht");
            }
            // Läuft das Gerät nicht (Treiber fehlt), ist unbekannt, was es kann
            else if (device.Instance is not null && !device.Capabilities.Keyboard)
            {
                error("Keys.Keyboard", $"{device.Config.Name} nimmt keine Tastatureingaben an");
            }
            else
            {
                keyboard = keyboardId;
            }
        }
        return new SceneKeys(groups, overrides, extras, keyboard);
    }

    /// <summary>Fehlermeldung, wenn Gerät oder Befehl nicht passen, sonst null und der Befehl in der Schreibweise des Geräts.</summary>
    private static string? BindingTarget(int deviceId, string? command, Dictionary<int, ManagedDevice> known, out string canonical)
    {
        canonical = command?.Trim() ?? "";
        if (!known.TryGetValue(deviceId, out var device))
        {
            return $"Gerät {deviceId} gibt es nicht";
        }
        if (canonical.Length == 0)
        {
            return "Befehl fehlt";
        }
        if (CanonicalCommand(device, canonical) is not { } match)
        {
            return $"{device.Config.Name} kennt den Befehl '{canonical}' nicht";
        }
        canonical = match;
        return null;
    }

    /// <summary>Befehl in der Schreibweise des Geräts; läuft das Gerät gerade nicht (Treiber fehlt), ungeprüft.</summary>
    private static string? CanonicalCommand(ManagedDevice device, string command) =>
        device.Instance is null
            ? command
            : device.Capabilities.Commands.FirstOrDefault(c => string.Equals(c.Id, command, StringComparison.OrdinalIgnoreCase))?.Id;

    private static async Task EnsureUniqueNameAsync(RemoteHubDb db, string name, int? exceptId, CancellationToken ct)
    {
        // Die Spalte hat die Sortierung NOCASE, der Vergleich ignoriert also Groß-/Kleinschreibung
        if (await db.Scenes.AnyAsync(s => s.Name == name && s.Id != exceptId, ct))
        {
            throw new ValidationException(nameof(SceneRequest.Name), $"Eine Szene mit dem Namen '{name}' gibt es schon");
        }
    }

    private static async Task SaveAsync(RemoteHubDb db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new ValidationException(nameof(SceneRequest.Name), "Eine Szene mit diesem Namen gibt es schon");
        }
    }
}
