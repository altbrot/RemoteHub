using System.Collections.Concurrent;
using System.Globalization;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Tests;

/// <summary>Protokoll aller Aufrufe an <see cref="RecordingDriver"/>-Geräte, pro Testhost.</summary>
public sealed class CallLog
{
    private readonly ConcurrentQueue<string> _entries = new();

    public IReadOnlyList<string> Entries => [.. _entries];

    public void Add(string entry) => _entries.Enqueue(entry);

    public void Clear() => _entries.Clear();
}

/// <summary>
/// Gerät für Szenen-Tests: protokolliert jeden Aufruf und spielt typische Eigenheiten echter Geräte nach.
/// Einstellungen: <c>readyMs</c> (nach dem Einschalten erst so spät verbunden, Eingänge vorher abgelehnt),
/// <c>delayMs</c> (jeder Aufruf dauert), <c>fail</c> (Einschalten scheitert), <c>swallow</c> (der erste
/// Eingangswechsel wird kurz bestätigt und dann zurückgenommen, wie ein verschluckter Denon-Befehl),
/// <c>keys</c> (zusätzliche Befehle wie bei der Bluetooth-Tastatur: „c=Kontextmenü“ → <c>Key_c</c>),
/// <c>keyboard</c> (nimmt Tastatureingaben an).
/// </summary>
public sealed class RecordingDriver(CallLog log) : IDeviceDriver
{
    public const string TypeName = "rec";

    public string Type => TypeName;

    public string DisplayName => "Aufzeichnung";

    public string Description => "Nur für Tests";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new("readyMs", "Bereit nach (ms)", SettingKind.Number, Required: false),
        new("delayMs", "Dauer pro Aufruf (ms)", SettingKind.Number, Required: false),
        new("fail", "Einschalten scheitert", SettingKind.Text, Required: false),
        new("swallow", "Ersten Eingangswechsel verschlucken", SettingKind.Text, Required: false),
        new("offline", "Startet eingeschaltet, aber ohne Verbindung", SettingKind.Text, Required: false),
        new("keys", "Zusätzliche Tasten", SettingKind.Text, Required: false),
        new("keyboard", "Nimmt Tastatureingaben an", SettingKind.Text, Required: false),
    ];

    public IDevice Create(DeviceContext context) => new RecordingDevice(context, log);
}

public sealed class RecordingDevice : DeviceBase, IKeyboardDevice
{
    private readonly CallLog _log;
    private readonly int _readyMs;
    private readonly int _delayMs;
    private readonly bool _fail;
    private bool _swallow;

    public RecordingDevice(DeviceContext context, CallLog log)
        : base(context, new DeviceCapabilities(
            PowerControl.Discrete,
            [new("A", "A"), new("B", "B"), new("C", "C")],
            new VolumeRange(0, 50, 1),
            [.. StandardCommands.Navigation, .. StandardCommands.Volume, StandardCommands.PlayPause, .. Keys(context.Get("keys"))],
            ReportsState: true,
            Keyboard: context.Get("keyboard") == "true"))
    {
        _log = log;
        _readyMs = Number(context.Get("readyMs"));
        _delayMs = Number(context.Get("delayMs"));
        _fail = context.Get("fail") == "true";
        _swallow = context.Get("swallow") == "true";
    }

    private static IEnumerable<DeviceCommand> Keys(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('=', 2, StringSplitOptions.TrimEntries))
            .Select(parts => new DeviceCommand("Key_" + parts[0], parts.Length == 2 ? parts[1] : parts[0]));

    private static int Number(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public override Task StartAsync(CancellationToken ct)
    {
        UpdateState(_ => Context.Get("offline") == "true"
            ? new DeviceState(ConnectionState.Disconnected, PowerState.Unknown, null, null, null)
            : new DeviceState(ConnectionState.Connected, PowerState.Off, "A", 10, false));
        return Task.CompletedTask;
    }

    public override async Task SetPowerAsync(bool on, CancellationToken ct)
    {
        await DelayAsync(ct);
        if (_fail)
        {
            throw new IOException("Gerät antwortet nicht");
        }
        _log.Add($"{Name}: {(on ? "Ein" : "Aus")}");
        if (on && _readyMs > 0)
        {
            // Wie der LG nach Wake-on-LAN: erst nach einer Weile verbunden und an
            UpdateState(s => s with { Connection = ConnectionState.Connecting });
            _ = Task.Delay(_readyMs, CancellationToken.None).ContinueWith(
                _ => UpdateState(s => s with { Connection = ConnectionState.Connected, Power = PowerState.On }), TaskScheduler.Default);
            return;
        }
        UpdateState(s => s with { Power = on ? PowerState.On : PowerState.Off });
    }

    public override async Task SetInputAsync(string inputId, CancellationToken ct)
    {
        await DelayAsync(ct);
        if (State.Connection != ConnectionState.Connected)
        {
            throw new IOException("noch nicht bereit");
        }
        _log.Add($"{Name}: Eingang {inputId}");
        var before = State.Input;
        UpdateState(s => s with { Input = inputId });
        if (_swallow)
        {
            _swallow = false;
            _ = Task.Delay(20, CancellationToken.None).ContinueWith(_ => UpdateState(s => s with { Input = before }), TaskScheduler.Default);
        }
    }

    public override async Task SetVolumeAsync(decimal volume, CancellationToken ct)
    {
        await DelayAsync(ct);
        _log.Add($"{Name}: Lautstärke {volume}");
        UpdateState(s => s with { Volume = volume });
    }

    public override async Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        await DelayAsync(ct);
        _log.Add($"{Name}: Befehl {commandId}");
    }

    public async Task SendKeyAsync(ushort usage, KeyboardModifiers modifiers, CancellationToken ct)
    {
        await DelayAsync(ct);
        _log.Add(modifiers == KeyboardModifiers.None ? $"{Name}: Taste 0x{usage:x2}" : $"{Name}: Taste 0x{usage:x2} mit {modifiers}");
    }

    private Task DelayAsync(CancellationToken ct) => _delayMs > 0 ? Task.Delay(_delayMs, ct) : Task.CompletedTask;
}
