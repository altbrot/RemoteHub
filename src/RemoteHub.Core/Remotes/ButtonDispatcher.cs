using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Remotes;

/// <summary>
/// Führt die Tasten der Fernbedienungen aus.
/// <list type="bullet">
/// <item>Ohne langen Druck wirkt eine Taste sofort beim Drücken. Festhalten wiederholt Lautstärke, Steuerkreuz und Kanal
/// (<see cref="RemoteKeys.Repeatable"/>, als logische Taste oder fester Gerätebefehl) und durchgereichte Tasten einer
/// Tastatur: erste Wiederholung nach
/// <see cref="RemoteOptions.RepeatDelay"/>, dann alle <see cref="RemoteOptions.RepeatInterval"/>, aber nie, bevor der
/// vorige Befehl fertig ist. So läuft nach dem Loslassen nichts nach.</item>
/// <item>Mit langem Druck entscheidet die Haltezeit (<see cref="RemoteOptions.LongPress"/>): früher losgelassen wirkt der
/// kurze Druck beim Loslassen, sonst wirkt der lange Druck einmal, sobald die Zeit um ist.</item>
/// </list>
/// Die Wiederholungen des Kernels zählen nicht.
/// </summary>
/// <remarks>
/// Ereignisse laufen über eine Warteschlange durch eine einzige Schleife; auch die Zeitgeber für den langen Druck melden
/// sich dort. Ausgeführt wird ohne Warten auf das Ergebnis, damit ein langsames Gerät die anderen nicht aufhält; die
/// Reihenfolge pro Gerät bleibt, weil jeder Befehl sofort in die Warteschlange des Geräts kommt (<see cref="ManagedDevice"/>).
/// </remarks>
public sealed class ButtonDispatcher(
    RemoteControl remote,
    SceneRunner runner,
    SceneService scenes,
    DeviceManager devices,
    IRemoteEventPublisher events,
    IOptions<RemoteOptions> options,
    ILogger<ButtonDispatcher> logger)
{
    private const int ReleaseAllValue = -1;
    private const int LongPressValue = -2;
    private readonly RemoteOptions _options = options.Value;
    private readonly Channel<Item> _queue = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true });
    // Nur in der Schleife verwendet, deshalb ohne Sperre
    private readonly Dictionary<(int RemoteId, string Button), CancellationTokenSource> _held = [];
    private readonly Dictionary<(int RemoteId, string Button), Pending> _pending = [];
    private readonly CancellationTokenSource _stopping = new();
    private long _sequence;
    private Task? _loop;

    /// <summary>Ausgelöste Wirkung einer Taste mit Ergebnis (ohne Wiederholungen). Kommt aus einem beliebigen Thread.</summary>
    public event Action<RemoteButtonEvent>? ButtonPressed;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_stopping.Token));

    public async Task StopAsync()
    {
        _queue.Writer.TryComplete();
        await _stopping.CancelAsync();
        if (_loop is not null)
        {
            await _loop;
        }
    }

    /// <summary>
    /// Taste gedrückt (1), losgelassen (0) oder vom Kernel wiederholt (2), mit ihrer Belegung. Ohne Belegung für kurzen
    /// und langen Druck ist die Taste „nicht belegt“. Blockiert nicht.
    /// </summary>
    /// <param name="modifiers">Beim Drücken gehaltene Strg-, Umschalt-, Alt- und Meta-Tasten, für <see cref="RemoteActionKind.Keyboard"/>.</param>
    public void Post(int remoteId, string remoteName, string button, int value, RemoteAction? press, RemoteAction? hold = null,
        KeyboardModifiers modifiers = KeyboardModifiers.None) =>
        _queue.Writer.TryWrite(new Item(remoteId, remoteName, button, value, press, hold, modifiers));

    /// <summary>Fernbedienung weg oder freigegeben: alle gehaltenen Tasten loslassen, ohne etwas auszulösen.</summary>
    public void ReleaseAll(int remoteId) => _queue.Writer.TryWrite(new Item(remoteId, "", "", ReleaseAllValue, null, null, KeyboardModifiers.None));

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(ct))
            {
                Handle(item, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        foreach (var key in _held.Keys.Concat(_pending.Keys).ToList())
        {
            Release(key);
        }
    }

    private void Handle(Item item, CancellationToken ct)
    {
        var key = (item.RemoteId, item.Button);
        switch (item.Value)
        {
            case ReleaseAllValue:
                foreach (var held in _held.Keys.Concat(_pending.Keys).Where(k => k.RemoteId == item.RemoteId).ToList())
                {
                    Release(held);
                }
                return;

            case LongPressValue:
                // Nur, wenn es noch derselbe Druck ist
                if (_pending.TryGetValue(key, out var waiting) && waiting.Sequence == item.Sequence)
                {
                    _pending.Remove(key);
                    _ = PressAsync(waiting.Item, waiting.Item.Hold!, isLong: true, hold: null, ct);
                }
                return;

            case InputButtonEvent.Released:
                if (_pending.Remove(key, out var pending))
                {
                    // Vor der Haltezeit losgelassen: kurzer Druck
                    pending.Timer.Cancel();
                    _ = PressAsync(pending.Item, pending.Item.Press ?? RemoteAction.None, isLong: false, hold: null, ct);
                }
                else
                {
                    Release(key);
                }
                return;

            case InputButtonEvent.Pressed:
                Pressed(item, key, ct);
                return;

            default:
                // Wiederholungen des Kernels: der Hub wiederholt selbst, im Takt der Geräte
                return;
        }
    }

    private void Pressed(Item item, (int RemoteId, string Button) key, CancellationToken ct)
    {
        // Falls das Loslassen verloren ging
        Release(key);
        if (item.Press is null && item.Hold is null)
        {
            logger.LogDebug("Taste {Button} an {Remote}: nicht belegt", item.Button, item.RemoteName);
            Raise(item, null, new Result(null, null, "Taste nicht belegt"), isLong: false);
            return;
        }
        if (item.Hold is not null)
        {
            var timer = new CancellationTokenSource();
            var sequence = ++_sequence;
            _pending[key] = new Pending(sequence, item, timer);
            _ = LongPressTimerAsync(item with { Value = LongPressValue, Sequence = sequence }, timer.Token);
            return;
        }

        var action = item.Press!;
        CancellationTokenSource? hold = null;
        if (IsRepeatable(action))
        {
            // Die Zeitgrenze schützt vor endlosem Wiederholen, wenn das Loslassen nie ankommt
            hold = new CancellationTokenSource(_options.MaxHold);
            _held[key] = hold;
        }
        // Läuft bis zum ersten echten Warten synchron, der Befehl steht damit schon in der Warteschlange des Geräts
        _ = PressAsync(item, action, isLong: false, hold?.Token, ct);
    }

    private async Task LongPressTimerAsync(Item elapsed, CancellationToken timer)
    {
        try
        {
            await Task.Delay(_options.LongPress, timer);
            _queue.Writer.TryWrite(elapsed);
        }
        catch (OperationCanceledException)
        {
            // Vorher losgelassen
        }
    }

    private static bool IsRepeatable(RemoteAction action) => action.Kind switch
    {
        RemoteActionKind.Key => RemoteKeys.Repeatable.Contains(action.Key!),
        RemoteActionKind.Command => RemoteKeys.Repeatable.Contains(action.Command!),
        // Wie an einer echten Tastatur, z. B. die Rücktaste
        RemoteActionKind.Keyboard => true,
        _ => false,
    };

    private void Release((int RemoteId, string Button) key)
    {
        if (_held.Remove(key, out var hold))
        {
            // Nicht Dispose: die Wiederholschleife kann das Token noch prüfen
            hold.Cancel();
        }
        if (_pending.Remove(key, out var pending))
        {
            pending.Timer.Cancel();
        }
    }

    private async Task PressAsync(Item item, RemoteAction action, bool isLong, CancellationToken? hold, CancellationToken ct)
    {
        // Ab dem Drücken gemessen, nicht ab dem Ende des ersten Befehls
        var firstRepeat = hold is { } token ? Task.Delay(_options.RepeatDelay, token) : null;
        var result = await ExecuteAsync(item, action, ct);
        Raise(item, action, result, isLong);
        if (firstRepeat is null || result.Error is not null)
        {
            return;
        }
        try
        {
            await firstRepeat;
            while (true)
            {
                // Losgelassen, während der vorige Befehl lief
                hold!.Value.ThrowIfCancellationRequested();
                var next = Task.Delay(_options.RepeatInterval, hold.Value);
                if ((await ExecuteAsync(item, action, ct)).Error is not null)
                {
                    return;
                }
                await next;
            }
        }
        catch (OperationCanceledException)
        {
            // Losgelassen
        }
    }

    private async Task<Result> ExecuteAsync(Item item, RemoteAction action, CancellationToken ct)
    {
        string? label = null;
        try
        {
            switch (action.Kind)
            {
                case RemoteActionKind.None:
                    return new Result(null, null, null);
                case RemoteActionKind.Key:
                    var key = await remote.PressAsync(action.Key!, ct);
                    return new Result(null, key.Device, null);
                case RemoteActionKind.Extra:
                    var extra = await remote.PressExtraAsync(action.Extra!, ct);
                    // Beschriftung wie in der Szene
                    return new Result(extra.Label, extra.Device, null);
                case RemoteActionKind.Command:
                    var device = devices.Get(action.DeviceId!.Value);
                    label = device.Capabilities.Commands.FirstOrDefault(c => string.Equals(c.Id, action.Command, StringComparison.OrdinalIgnoreCase))?.Label;
                    if (label is null && device.Instance is not null)
                    {
                        throw new RemoteKeyNotAssignedException(
                            $"Die Taste ist auf „{action.Command}“ gelegt, das kennt {device.Config.Name} nicht mehr. Bitte die Belegung anpassen.");
                    }
                    await device.SendCommandAsync(action.Command!, ct);
                    return new Result(label, device.Config.Name, null);
                case RemoteActionKind.Scene:
                    var scene = await scenes.GetAsync(action.SceneId!.Value, ct);
                    label = $"Szene „{scene.Name}“";
                    await runner.StartSceneAsync(scene.Id, ct);
                    return new Result(label, null, null);
                case RemoteActionKind.AllOff:
                    await runner.TurnOffAsync(ct);
                    return new Result(null, null, null);
                case RemoteActionKind.Keyboard:
                    label = KeyboardKeys.Describe(item.Button, item.Modifiers);
                    var keyboard = await remote.PressKeyboardAsync(item.Button, item.Modifiers, ct);
                    return new Result(label, keyboard, null);
                case RemoteActionKind.Event:
                    label = action.Label;
                    events.Publish(new RemoteEvent(item.RemoteId, item.RemoteName, action.Event!));
                    return new Result(label, "MQTT", null);
                default:
                    return new Result(null, null, $"Wirkung {action.Kind} unbekannt");
            }
        }
        catch (RemoteKeyNotAssignedException ex)
        {
            logger.LogDebug("Taste {Button} an {Remote}: {Message}", item.Button, item.RemoteName, ex.Message);
            return new Result(label, null, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new Result(label, null, "abgebrochen");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Taste {Button} an {Remote} ({Action}): {Message}", item.Button, item.RemoteName, label ?? action.Label, ex.Message);
            return new Result(label, null, ex.Message);
        }
    }

    private void Raise(Item item, RemoteAction? action, Result result, bool isLong)
    {
        try
        {
            ButtonPressed?.Invoke(new RemoteButtonEvent(
                item.RemoteId, item.RemoteName, item.Button, result.Label ?? action?.Label, result.Target, result.Error,
                DateTimeOffset.Now, isLong));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tastendruck konnte nicht gemeldet werden");
        }
    }

    private sealed record Item(
        int RemoteId, string RemoteName, string Button, int Value, RemoteAction? Press, RemoteAction? Hold, KeyboardModifiers Modifiers,
        long Sequence = 0);

    /// <summary>Taste mit langem Druck ist unten, die Haltezeit läuft.</summary>
    private sealed record Pending(long Sequence, Item Item, CancellationTokenSource Timer);

    /// <param name="Label">Beschriftung mit Namen (Gerätebefehl, Szene), sonst die der Wirkung.</param>
    private sealed record Result(string? Label, string? Target, string? Error);
}
