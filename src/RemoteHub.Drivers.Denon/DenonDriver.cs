using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.Denon;

/// <summary>
/// Denon- und Marantz-AV-Receiver über das Telnet-Protokoll (Port 23). Getestet mit dem AVR-X2100W.
/// Der AVR erlaubt nur eine Telnet-Verbindung: andere Programme (z. B. FHEM DENON_AVR) vorher abschalten.
/// </summary>
public sealed class DenonDriver : IDeviceDriver
{
    public const string TypeName = "denon";
    public const string HostKey = "host";
    public const string PortKey = "port";
    public const string InputsKey = "inputs";

    public const string DefaultInputs =
        "SAT/CBL=SAT/CBL, BD=Blu-ray, DVD=DVD, GAME=Game, MPLAY=Media Player, TV=TV Audio, CD=CD, BT=Bluetooth, NET=Netzwerk, TUNER=Tuner, AUX1=AUX";

    public string Type => TypeName;

    public string DisplayName => "Denon/Marantz AV-Receiver";

    public string Description =>
        "Steuerung über Telnet (Port 23) mit Rückmeldung. Der AVR erlaubt nur eine Telnet-Verbindung gleichzeitig, andere Programme vorher abschalten.";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(HostKey, "Adresse", SettingKind.Host, Required: true, "IP-Adresse oder Hostname des AVR"),
        new(InputsKey, "Eingänge", SettingKind.Text, Required: false,
            "Kürzel wie im Telnet-Protokoll, optional mit eigenem Namen: SAT/CBL=Sky, GAME=PS5", DefaultInputs),
        new(PortKey, "Port", SettingKind.Number, Required: false, null, "23"),
    ];

    public IDevice Create(DeviceContext context) => new DenonDevice(context, DenonTimings.Default);
}

internal sealed class DenonDevice : DeviceBase
{
    /// <summary>Befehle mit festem Telnet-Text. Power und Mute hängen vom Zustand ab und stehen nicht hier.</summary>
    private static readonly Dictionary<string, (string Label, string Telnet)> FixedCommands = new()
    {
        [StandardCommands.VolumeUp.Id] = (StandardCommands.VolumeUp.Label, "MVUP"),
        [StandardCommands.VolumeDown.Id] = (StandardCommands.VolumeDown.Label, "MVDOWN"),
        [StandardCommands.Up.Id] = (StandardCommands.Up.Label, "MNCUP"),
        [StandardCommands.Down.Id] = (StandardCommands.Down.Label, "MNCDN"),
        [StandardCommands.Left.Id] = (StandardCommands.Left.Label, "MNCLT"),
        [StandardCommands.Right.Id] = (StandardCommands.Right.Label, "MNCRT"),
        [StandardCommands.Ok.Id] = (StandardCommands.Ok.Label, "MNENT"),
        [StandardCommands.Back.Id] = (StandardCommands.Back.Label, "MNRTN"),
        [StandardCommands.Menu.Id] = (StandardCommands.Menu.Label, "MNMEN ON"),
        ["SoundAuto"] = ("Klang: Auto", "MSAUTO"),
        ["SoundStereo"] = ("Klang: Stereo", "MSSTEREO"),
        ["SoundDirect"] = ("Klang: Direct", "MSDIRECT"),
        ["SoundPureDirect"] = ("Klang: Pure Direct", "MSPURE DIRECT"),
        ["SoundMovie"] = ("Klang: Film", "MSMOVIE"),
        ["SoundMusic"] = ("Klang: Musik", "MSMUSIC"),
        ["SoundGame"] = ("Klang: Spiel", "MSGAME"),
        ["Quick1"] = ("Quick Select 1", "MSQUICK1"),
        ["Quick2"] = ("Quick Select 2", "MSQUICK2"),
        ["Quick3"] = ("Quick Select 3", "MSQUICK3"),
        ["Quick4"] = ("Quick Select 4", "MSQUICK4"),
    };

    /// <summary>Abfragen nach dem Verbinden: Hauptzone, Eingang, Lautstärke, Stumm.</summary>
    private static readonly string[] StatusQueries = ["ZM?", "SI?", "MV?", "MU?"];

    private readonly DenonConnection _connection;
    private readonly DenonTimings _timings;
    private readonly CancellationTokenSource _disposed = new();

    public DenonDevice(DeviceContext context, DenonTimings timings) : base(context, BuildCapabilities(context, DenonProtocol.VolumeMax))
    {
        _timings = timings;
        var port = int.TryParse(context.Get(DenonDriver.PortKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 23;
        _connection = new DenonConnection(context.Get(DenonDriver.HostKey) ?? "", port, context.Name, timings, context.Logger);
        _connection.LineReceived += OnLine;
        _connection.ConnectionChanged += OnConnectionChanged;
    }

    private static DeviceCapabilities BuildCapabilities(DeviceContext context, decimal maxVolume)
    {
        var commands = new List<DeviceCommand> { StandardCommands.Power, StandardCommands.Mute };
        commands.AddRange(FixedCommands.Select(c => new DeviceCommand(c.Key, c.Value.Label)));
        return new DeviceCapabilities(
            PowerControl.Discrete,
            DenonProtocol.ParseInputs(context.Get(DenonDriver.InputsKey) ?? DenonDriver.DefaultInputs),
            new VolumeRange(0, maxVolume, DenonProtocol.VolumeStep),
            commands,
            ReportsState: true);
    }

    public override Task StartAsync(CancellationToken ct)
    {
        UpdateState(s => s with { Connection = ConnectionState.Connecting });
        _connection.Start();
        return Task.CompletedTask;
    }

    // Einschalten nur der Hauptzone: PWON würde auch Zone 2 einschalten. Ausschalten mit PWSTANDBY (alle Zonen).
    public override Task SetPowerAsync(bool on, CancellationToken ct) =>
        SendAsync(on ? "ZMON" : "PWSTANDBY", "ZM?", s => s with { Power = on ? PowerState.On : PowerState.Off }, ct);

    public override Task SetInputAsync(string inputId, CancellationToken ct) =>
        SendAsync("SI" + inputId, "SI?", s => s with { Input = inputId }, ct);

    public override Task SetVolumeAsync(decimal volume, CancellationToken ct) =>
        SendAsync("MV" + DenonProtocol.FormatVolume(volume), "MV?", s => s with { Volume = volume }, ct);

    public override Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        if (commandId == StandardCommands.Power.Id)
        {
            return SetPowerAsync(State.Power != PowerState.On, ct);
        }
        if (commandId == StandardCommands.Mute.Id)
        {
            var mute = State.Muted != true;
            return SendAsync(mute ? "MUON" : "MUOFF", "MU?", s => s with { Muted = mute }, ct);
        }
        var telnet = FixedCommands[commandId].Telnet;
        var followUp = telnet.StartsWith("MV", StringComparison.Ordinal) ? "MV?" : null;
        return SendAsync(telnet, followUp, null, ct);
    }

    /// <summary>
    /// Schickt den Befehl, zeigt das erwartete Ergebnis sofort an und fragt kurz danach nach,
    /// weil der AVR nicht jeden Befehl bestätigt (in Phase 0 fehlte die Antwort auf MV25).
    /// </summary>
    private async Task SendAsync(string command, string? followUp, Func<DeviceState, DeviceState>? expected, CancellationToken ct)
    {
        await _connection.SendAsync(command, ct);
        if (expected is not null)
        {
            UpdateState(expected);
        }
        if (followUp is not null)
        {
            _ = FollowUpAsync(followUp);
        }
    }

    private async Task FollowUpAsync(string query)
    {
        try
        {
            await Task.Delay(_timings.FollowUpDelay, _disposed.Token);
            await _connection.SendAsync(query, _disposed.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or DeviceUnavailableException)
        {
        }
    }

    private void OnLine(string line)
    {
        UpdateState(s => DenonProtocol.Apply(s, line, out _));
        if (line.StartsWith("MVMAX", StringComparison.Ordinal)
            && DenonProtocol.ParseVolume(line[5..].Trim()) is { } max
            && Capabilities.Volume?.Max != max)
        {
            // Lautstärkelimit des AVR, damit der Regler nicht weiter geht, als der AVR zulässt
            UpdateCapabilities(Capabilities with { Volume = new VolumeRange(0, max, DenonProtocol.VolumeStep) });
        }
    }

    private void OnConnectionChanged(bool connected)
    {
        UpdateState(s => s with { Connection = connected ? ConnectionState.Connected : ConnectionState.Disconnected });
        if (connected)
        {
            _ = QueryStatusAsync();
        }
    }

    private async Task QueryStatusAsync()
    {
        try
        {
            foreach (var query in StatusQueries)
            {
                await _connection.SendAsync(query, _disposed.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or DeviceUnavailableException)
        {
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        _connection.LineReceived -= OnLine;
        _connection.ConnectionChanged -= OnConnectionChanged;
        await _connection.DisposeAsync();
        await base.DisposeAsync();
    }
}

public static class DenonDriverExtensions
{
    public static IServiceCollection AddDenonDriver(this IServiceCollection services) =>
        services.AddDeviceDriver<DenonDriver>();
}
