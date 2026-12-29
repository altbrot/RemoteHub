using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Remotes;

public sealed class RemoteNotFoundException(int id) : Exception($"Fernbedienung {id} gibt es nicht")
{
    public int RemoteId { get; } = id;
}

/// <summary>
/// Fernbedienungen: erkannte aus den Eingabequellen, verwendete aus der Datenbank. Verwendete und eingeschaltete
/// Fernbedienungen werden exklusiv belegt, ihre Tasten gehen mit der Belegung (eigene, sonst Standard) an den
/// <see cref="ButtonDispatcher"/>. Beim Anlernen geht der nächste Druck nur an das Anlernen.
/// </summary>
public sealed partial class RemoteService : IHostedService
{
    public const int MaxNameLength = 100;
    public const int MaxExtraLength = 30;
    public const int MaxEventLength = 40;
    private const int MaxButtons = 300;
    private readonly IDbContextFactory<RemoteHubDb> _dbFactory;
    private readonly IReadOnlyList<IInputSource> _sources;
    private readonly ButtonDispatcher _dispatcher;
    private readonly DeviceManager _devices;
    private readonly ILogger<RemoteService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Eingeschaltete Fernbedienungen nach Kennung; wird bei jedem Tastendruck gelesen
    private volatile IReadOnlyDictionary<string, KnownRemote> _active = new Dictionary<string, KnownRemote>();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _learning = new();
    // Gehaltene Strg-, Umschalt-, Alt- und Meta-Tasten pro Fernbedienung (Kennung)
    private readonly ConcurrentDictionary<string, KeyboardModifiers> _modifiers = new();
    private HashSet<string> _connected = [];

    public RemoteService(
        IDbContextFactory<RemoteHubDb> dbFactory,
        IEnumerable<IInputSource> sources,
        ButtonDispatcher dispatcher,
        DeviceManager devices,
        ILogger<RemoteService> logger)
    {
        _dbFactory = dbFactory;
        _sources = sources.ToList();
        _dispatcher = dispatcher;
        _devices = devices;
        _logger = logger;
    }

    /// <summary>Angesteckt, abgezogen, übernommen, geändert oder gelöscht. Kann aus einem beliebigen Thread kommen.</summary>
    public event Action? RemotesChanged;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var source in _sources)
        {
            source.Changed += OnSourceChanged;
            source.Button += OnButton;
        }
        _dispatcher.Start();
        _connected = Detected().Keys.ToHashSet();
        await ApplyAsync(cancellationToken);
        foreach (var source in _sources)
        {
            source.Start();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var source in _sources)
        {
            source.Button -= OnButton;
            source.Changed -= OnSourceChanged;
            source.Stop();
        }
        foreach (var learning in _learning.Values)
        {
            learning.TrySetCanceled();
        }
        await _dispatcher.StopAsync();
    }

    public async Task<IReadOnlyList<RemoteInfo>> ListAsync(CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var saved = await db.Remotes.AsNoTracking().ToListAsync(ct);
        var detected = Detected();
        var errors = Errors();
        var savedInfos = saved
            .Select(r => ToInfo(r, detected.GetValueOrDefault(r.Identity), errors))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);
        var newInfos = detected.Values
            .Where(g => saved.All(r => r.Identity != g.Identity))
            .Select(g => new RemoteInfo(null, g.Identity, g.Name, g.Bus, Enabled: false, Connected: true, Error: null, Interfaces(g), []));
        return [.. savedInfos, .. newInfos];
    }

    /// <summary>Erkannte Fernbedienung verwenden: speichern, exklusiv belegen, Tasten auswerten.</summary>
    public async Task<RemoteInfo> AdoptAsync(RemoteAdoptRequest request, CancellationToken ct)
    {
        var identity = request.Identity?.Trim() ?? "";
        if (!Detected().TryGetValue(identity, out var group))
        {
            throw new ValidationException(nameof(RemoteAdoptRequest.Identity), $"Keine Fernbedienung „{identity}“ angesteckt");
        }
        return await ChangeAsync(async db =>
        {
            var entity = await db.Remotes.FirstOrDefaultAsync(r => r.Identity == identity, ct);
            if (entity is null)
            {
                entity = new RemoteEntity { Identity = identity, Name = Truncate(group.Name), Enabled = true };
                db.Remotes.Add(entity);
            }
            else
            {
                entity.Enabled = true;
            }
            _logger.LogInformation("Fernbedienung {Name} ({Identity}) wird verwendet", entity.Name, identity);
            return entity;
        }, ct);
    }

    public async Task<RemoteInfo> UpdateAsync(int id, RemoteUpdateRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            throw new ValidationException(nameof(RemoteUpdateRequest.Name), $"Name mit 1 bis {MaxNameLength} Zeichen");
        }
        return await ChangeAsync(async db =>
        {
            var entity = await db.Remotes.FindAsync([id], ct) ?? throw new RemoteNotFoundException(id);
            entity.Name = name;
            entity.Enabled = request.Enabled;
            return entity;
        }, ct);
    }

    /// <summary>Eigene Belegung ersetzen. Tasten, die hier fehlen, haben wieder die Standardbelegung.</summary>
    public async Task<RemoteInfo> SetButtonsAsync(int id, IReadOnlyList<RemoteButtonMapping>? buttons, CancellationToken ct)
    {
        return await ChangeAsync(async db =>
        {
            var entity = await db.Remotes.FindAsync([id], ct) ?? throw new RemoteNotFoundException(id);
            var sceneIds = (await db.Scenes.Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            entity.Buttons = ValidateButtons(buttons ?? [], sceneIds);
            return entity;
        }, ct);
    }

    /// <summary>Feste Gerätebefehle in der eigenen Belegung auf umbenannte Befehle umstellen. Liefert die Namen der geänderten Fernbedienungen.</summary>
    public async Task<IReadOnlyList<string>> RenameCommandsAsync(int deviceId, IReadOnlyDictionary<string, string> renames, CancellationToken ct)
    {
        RemoteAction? Rename(RemoteAction? action) =>
            action is { Kind: RemoteActionKind.Command, Command: { } command } && action.DeviceId == deviceId
                && renames.TryGetValue(command, out var to)
                ? action with { Command = to }
                : action;

        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var changed = new List<string>();
            foreach (var remote in await db.Remotes.ToListAsync(ct))
            {
                var buttons = remote.Buttons.Select(b => b with { Press = Rename(b.Press)!, Hold = Rename(b.Hold) }).ToList();
                if (!buttons.SequenceEqual(remote.Buttons))
                {
                    remote.Buttons = buttons;
                    changed.Add(remote.Name);
                }
            }
            if (changed.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                await ApplyLockedAsync(ct);
            }
            return changed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Nicht mehr verwenden: freigeben und vergessen. Angesteckt erscheint sie wieder als erkannt.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        await ChangeAsync(async db =>
        {
            var entity = await db.Remotes.FindAsync([id], ct) ?? throw new RemoteNotFoundException(id);
            db.Remotes.Remove(entity);
            _logger.LogInformation("Fernbedienung {Name} ({Identity}) entfernt", entity.Name, entity.Identity);
            return entity;
        }, ct);
    }

    /// <summary>
    /// Wartet auf den nächsten Tastendruck an dieser Fernbedienung und liefert die Taste. Der Druck löst nichts aus.
    /// Ein neues Anlernen an derselben Fernbedienung beendet ein laufendes (das liefert dann nichts).
    /// </summary>
    public async Task<RemoteLearnResponse> LearnAsync(int id, TimeSpan timeout, CancellationToken ct)
    {
        RemoteEntity entity;
        await using (var db = await _dbFactory.CreateDbContextAsync(ct))
        {
            entity = await db.Remotes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new RemoteNotFoundException(id);
        }
        if (!entity.Enabled || !_active.ContainsKey(entity.Identity))
        {
            throw new DeviceUnavailableException($"„{entity.Name}“ ist ausgeschaltet");
        }
        if (!Detected().ContainsKey(entity.Identity))
        {
            throw new DeviceUnavailableException($"„{entity.Name}“ ist nicht angesteckt");
        }
        return await WaitForButtonAsync(entity.Identity, timeout, ct);
    }

    private async Task<RemoteLearnResponse> WaitForButtonAsync(string identity, TimeSpan timeout, CancellationToken ct)
    {
        var learning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_learning.TryRemove(identity, out var previous))
        {
            previous.TrySetCanceled();
        }
        _learning[identity] = learning;
        try
        {
            return new RemoteLearnResponse(true, await learning.Task.WaitAsync(timeout, ct));
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return new RemoteLearnResponse(false);
        }
        finally
        {
            _learning.TryRemove(KeyValuePair.Create(identity, learning));
        }
    }

    /// <summary>Änderung speichern, Fernbedienungen neu anwenden, Info zurück. Nacheinander, nie gleichzeitig.</summary>
    private async Task<RemoteInfo> ChangeAsync(Func<RemoteHubDb, Task<RemoteEntity>> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var entity = await change(db);
            await db.SaveChangesAsync(ct);
            await ApplyLockedAsync(ct);
            return ToInfo(entity, Detected().GetValueOrDefault(entity.Identity), Errors());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Fernbedienungen neu aus der Datenbank übernehmen (nach „Einstellungen laden“).</summary>
    internal Task ReloadAsync(CancellationToken ct) => ApplyAsync(ct);

    private async Task ApplyAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await ApplyLockedAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Eingeschaltete Fernbedienungen an die Quellen geben; gehaltene Tasten der übrigen loslassen.</summary>
    private async Task ApplyLockedAsync(CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        List<RemoteEntity> enabled;
        try
        {
            enabled = await db.Remotes.AsNoTracking().Where(r => r.Enabled).ToListAsync(ct);
        }
        catch (SqliteException ex)
        {
            _logger.LogError(ex, "Fernbedienungen konnten nicht geladen werden");
            enabled = [];
        }
        var previous = _active;
        _active = enabled.ToDictionary(
            r => r.Identity,
            r => new KnownRemote(r.Id, r.Name, r.Buttons.ToDictionary(b => b.Button, StringComparer.OrdinalIgnoreCase)));
        foreach (var gone in previous.Where(p => !_active.ContainsKey(p.Key)))
        {
            _dispatcher.ReleaseAll(gone.Value.Id);
            _modifiers.TryRemove(gone.Key, out _);
        }
        var identities = _active.Keys.ToHashSet();
        foreach (var source in _sources)
        {
            source.SetActive(identities);
        }
        RemotesChanged?.Invoke();
    }

    private void OnSourceChanged()
    {
        var connected = Detected().Keys.ToHashSet();
        var previous = Interlocked.Exchange(ref _connected, connected);
        foreach (var identity in connected.Except(previous))
        {
            _logger.LogInformation("Fernbedienung {Identity} angesteckt", identity);
        }
        foreach (var identity in previous.Except(connected))
        {
            _logger.LogInformation("Fernbedienung {Identity} abgezogen", identity);
            _modifiers.TryRemove(identity, out _);
            if (_active.TryGetValue(identity, out var remote))
            {
                _dispatcher.ReleaseAll(remote.Id);
            }
        }
        RemotesChanged?.Invoke();
    }

    private void OnButton(InputButtonEvent e)
    {
        if (!_active.TryGetValue(e.Identity, out var remote))
        {
            return;
        }
        if (e.Value == InputButtonEvent.Pressed && _learning.TryRemove(e.Identity, out var learning))
        {
            learning.TrySetResult(e.Button);
            return;
        }
        if (remote.Buttons.TryGetValue(e.Button, out var own))
        {
            _dispatcher.Post(remote.Id, remote.Name, e.Button, e.Value, own.Press, own.Hold, _modifiers.GetValueOrDefault(e.Identity));
            return;
        }
        if (KeyboardKeys.Modifier(e.Button) is { } modifier)
        {
            TrackModifier(e.Identity, modifier, e.Value);
            return;
        }
        var modifiers = _modifiers.GetValueOrDefault(e.Identity);
        _dispatcher.Post(remote.Id, remote.Name, e.Button, e.Value, Standard(e.Button, modifiers), hold: null, modifiers);
    }

    /// <summary>
    /// Standardbelegung, sonst Tasten einer Tastatur an die Tastatur der Szene. Mit gehaltener Strg-, Umschalt-, Alt- oder
    /// Meta-Taste geht jede Tastaturtaste an die Tastatur (Umschalt+1 = „!“), auch wenn sie sonst eine Wirkung hat.
    /// </summary>
    private static RemoteAction? Standard(string button, KeyboardModifiers modifiers)
    {
        var standard = DefaultButtonMap.Find(button);
        return KeyboardKeys.IsKey(button) && (standard is null || modifiers != KeyboardModifiers.None) ? RemoteAction.Keyboard : standard;
    }

    /// <summary>Strg, Umschalt, Alt und Meta lösen nichts aus, sie gelten für die Tasten, die währenddessen kommen.</summary>
    private void TrackModifier(string identity, KeyboardModifiers modifier, int value)
    {
        switch (value)
        {
            case InputButtonEvent.Pressed:
                _modifiers.AddOrUpdate(identity, modifier, (_, held) => held | modifier);
                break;
            case InputButtonEvent.Released:
                _modifiers.AddOrUpdate(identity, KeyboardModifiers.None, (_, held) => held & ~modifier);
                break;
        }
    }

    private List<RemoteButtonMapping> ValidateButtons(IReadOnlyList<RemoteButtonMapping> buttons, IReadOnlySet<int> sceneIds)
    {
        var errors = new Dictionary<string, string[]>();
        if (buttons.Count > MaxButtons)
        {
            throw new ValidationException("Buttons", $"Höchstens {MaxButtons} Tasten");
        }
        var result = new List<RemoteButtonMapping>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < buttons.Count; i++)
        {
            var field = $"Buttons[{i}]";
            var mapping = buttons[i];
            var button = CanonicalButton(mapping?.Button);
            if (button is null)
            {
                errors[$"{field}.Button"] = [$"Unbekannte Taste „{mapping?.Button}“"];
                continue;
            }
            if (!seen.Add(button))
            {
                errors[$"{field}.Button"] = [$"{button} ist doppelt belegt"];
                continue;
            }
            var press = ValidateAction(mapping!.Press, button, $"{field}.Press", sceneIds, errors);
            var hold = mapping.Hold is null || mapping.Hold.Kind == RemoteActionKind.None
                ? null
                : ValidateAction(mapping.Hold, button, $"{field}.Hold", sceneIds, errors);
            if (press is not null)
            {
                result.Add(new RemoteButtonMapping(button, press, hold));
            }
        }
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
        return result;
    }

    /// <summary>Gleiche Schreibweise wie die Live-Anzeige: „KEY_C“, „BTN_LEFT“, „KEY_0x2c5“, „SCAN_0xc0223“.</summary>
    private static string? CanonicalButton(string? button)
    {
        button = button?.Trim() ?? "";
        if (ScanButton().Match(button) is { Success: true } scan)
        {
            return "SCAN_0x" + uint.Parse(scan.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString("x", CultureInfo.InvariantCulture);
        }
        return InputKeyNames.Code(button) is { } code ? InputKeyNames.Name(code) : null;
    }

    [GeneratedRegex("^SCAN_0x([0-9a-f]{1,8})$", RegexOptions.IgnoreCase)]
    private static partial Regex ScanButton();

    // Wird Wert eines Lesewerts in FHEM und event_type in Home Assistant
    [GeneratedRegex(@"^[\p{L}\p{N}_-]+$")]
    private static partial Regex EventNamePattern();

    private RemoteAction? ValidateAction(RemoteAction? action, string button, string field, IReadOnlySet<int> sceneIds, Dictionary<string, string[]> errors)
    {
        switch (action?.Kind)
        {
            case null:
                errors[field] = ["Wirkung fehlt"];
                return null;
            case RemoteActionKind.None:
                return RemoteAction.None;
            case RemoteActionKind.AllOff:
                return RemoteAction.AllOff;
            case RemoteActionKind.Key:
                if (RemoteKeys.Find(action.Key ?? "") is { } key)
                {
                    return RemoteAction.ForKey(key);
                }
                errors[$"{field}.Key"] = [$"Unbekannte Taste „{action.Key}“"];
                return null;
            case RemoteActionKind.Extra:
                var label = action.Extra?.Trim() ?? "";
                if (label.Length is > 0 and <= MaxExtraLength)
                {
                    return new RemoteAction(RemoteActionKind.Extra, Extra: label);
                }
                errors[$"{field}.Extra"] = [$"Beschriftung der Zusatztaste mit 1 bis {MaxExtraLength} Zeichen"];
                return null;
            case RemoteActionKind.Command:
                if (_devices.Devices.FirstOrDefault(d => d.Config.Id == action.DeviceId) is not { } device)
                {
                    errors[$"{field}.DeviceId"] = ["Gerät gibt es nicht"];
                    return null;
                }
                if (device.Capabilities.Commands.FirstOrDefault(c => string.Equals(c.Id, action.Command, StringComparison.OrdinalIgnoreCase)) is not { } command)
                {
                    errors[$"{field}.Command"] = [$"{device.Config.Name} kennt den Befehl „{action.Command}“ nicht"];
                    return null;
                }
                return new RemoteAction(RemoteActionKind.Command, DeviceId: device.Config.Id, Command: command.Id);
            case RemoteActionKind.Scene:
                if (action.SceneId is { } sceneId && sceneIds.Contains(sceneId))
                {
                    return new RemoteAction(RemoteActionKind.Scene, SceneId: sceneId);
                }
                errors[$"{field}.SceneId"] = ["Szene gibt es nicht"];
                return null;
            case RemoteActionKind.Keyboard:
                if (KeyboardKeys.IsKey(button))
                {
                    return RemoteAction.Keyboard;
                }
                errors[field] = [$"{button} ist keine Taste einer Tastatur und lässt sich nicht durchreichen"];
                return null;
            case RemoteActionKind.Event:
                var name = action.Event?.Trim() ?? "";
                if (name.Length is > 0 and <= MaxEventLength && EventNamePattern().IsMatch(name))
                {
                    return new RemoteAction(RemoteActionKind.Event, Event: name);
                }
                errors[$"{field}.Event"] = [$"Name des Ereignisses mit 1 bis {MaxEventLength} Zeichen: Buchstaben, Ziffern, _ und -"];
                return null;
            default:
                errors[field] = [$"Unbekannte Wirkung {action.Kind}"];
                return null;
        }
    }

    private Dictionary<string, InputGroup> Detected()
    {
        var groups = new Dictionary<string, InputGroup>();
        foreach (var group in _sources.SelectMany(s => RemoteGrouping.Group(s.Devices)))
        {
            groups.TryAdd(group.Identity, group);
        }
        return groups;
    }

    private Dictionary<string, string> Errors()
    {
        var errors = new Dictionary<string, string>();
        foreach (var (identity, error) in _sources.SelectMany(s => s.Errors))
        {
            errors.TryAdd(identity, error);
        }
        return errors;
    }

    private static RemoteInfo ToInfo(RemoteEntity entity, InputGroup? group, IReadOnlyDictionary<string, string> errors) => new(
        entity.Id,
        entity.Identity,
        entity.Name,
        group?.Bus ?? (entity.Identity.StartsWith("bluetooth:", StringComparison.Ordinal) ? "Bluetooth" : "USB"),
        entity.Enabled,
        Connected: group is not null,
        Error: entity.Enabled && group is not null ? errors.GetValueOrDefault(entity.Identity) : null,
        group is null ? [] : Interfaces(group),
        entity.Buttons);

    private static List<RemoteInterface> Interfaces(InputGroup group) =>
        [.. group.Devices.Select(d => new RemoteInterface(d.Name, d.Node))];

    private static string Truncate(string name) => name.Length <= MaxNameLength ? name : name[..MaxNameLength];

    private sealed record KnownRemote(int Id, string Name, IReadOnlyDictionary<string, RemoteButtonMapping> Buttons);
}
