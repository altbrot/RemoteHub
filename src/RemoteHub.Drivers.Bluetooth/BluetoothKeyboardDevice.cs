using Microsoft.Extensions.Logging;
using RemoteHub.Bluetooth;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.Bluetooth;

/// <summary>Verbindung zur Tastatur (BlueZ und HID-Kanäle); in Tests nachgebildet.</summary>
internal interface IKeyboardLink : IAsyncDisposable
{
    /// <summary>Ein Host ist verbunden, Tasten kommen an.</summary>
    bool IsConnected { get; }

    /// <summary>Der gekoppelte Host lehnt wiederholt ab (kennt die Kopplung nicht mehr).</summary>
    bool HostRejects { get; }

    /// <summary>Verbindung, Kopplungsmodus oder Ablehnung haben sich geändert.</summary>
    event Action? Changed;

    /// <summary>Im Kopplungsmodus hat sich ein Host gekoppelt und verbunden (Adresse).</summary>
    event Action<string>? HostPaired;

    /// <summary>Baut die Verbindung bei Bedarf selbst auf; Fehler als <see cref="InvalidOperationException"/>.</summary>
    Task PressAsync(HidKey key, CancellationToken ct);

    /// <summary>false, wenn BlueZ die Anmeldung verloren hat (z. B. nach einem Neustart von bluetoothd).</summary>
    Task<bool> IsAliveAsync();

    Task<bool> HasPairedHostAsync();

    Task StartPairingAsync(TimeSpan duration);

    Task StopPairingAsync();

    Task UnpairAsync();
}

internal sealed class ClassicKeyboardLink(ClassicKeyboard keyboard) : IKeyboardLink
{
    public bool IsConnected => keyboard.IsConnected;

    public bool HostRejects => keyboard.HostRejects;

    public event Action? Changed
    {
        add => keyboard.Changed += value;
        remove => keyboard.Changed -= value;
    }

    public event Action<string>? HostPaired
    {
        add => keyboard.HostPaired += value;
        remove => keyboard.HostPaired -= value;
    }

    public Task PressAsync(HidKey key, CancellationToken ct) => keyboard.PressAsync(key, ct);

    public async Task<bool> IsAliveAsync()
    {
        try
        {
            return await keyboard.IsRegisteredAsync();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<bool> HasPairedHostAsync() => (await keyboard.GetHostsAsync()).Any(h => h.Paired);

    public Task StartPairingAsync(TimeSpan duration) => keyboard.StartPairingAsync(duration);

    public Task StopPairingAsync() => keyboard.StopPairingAsync();

    public Task UnpairAsync() => keyboard.UnpairAsync();

    public ValueTask DisposeAsync() => keyboard.DisposeAsync();
}

internal sealed record BluetoothKeyboardOptions
{
    public static BluetoothKeyboardOptions Default { get; } = new();

    public Func<string?, string, Action<string>, Task<IKeyboardLink>> Connect { get; init; } =
        async (adapter, name, log) => new ClassicKeyboardLink(await ClassicKeyboard.StartAsync(adapter, name, log));

    /// <summary>So oft wird geprüft, ob BlueZ die Anmeldung noch kennt und ob ein Host gekoppelt ist.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wartezeit nach einem Fehlschlag (BlueZ fehlt, Adapter weg …).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// So lange ist der Hub beim Koppeln auffindbar. Kürzer als die 100 s, nach denen der HttpClient der
    /// Oberfläche aufgibt, weil der Aufruf bis zum Ende wartet.
    /// </summary>
    public TimeSpan PairingWindow { get; init; } = TimeSpan.FromSeconds(90);
}

/// <summary>
/// Der Hub als Bluetooth-Tastatur (klassisches Bluetooth, HID). Hält die Anmeldung bei BlueZ; die Verbindung zum
/// gekoppelten Host baut <see cref="ClassicKeyboard"/> selbst auf, auch nach Neustarts. Gekoppelt wird aus der
/// Oberfläche: Der Hub wird auffindbar, am Gerät wählt man ihn als Zubehör aus.
/// </summary>
internal sealed class BluetoothKeyboardDevice : DeviceBase, IUnpairableDevice, IKeyboardDevice
{
    private static readonly (DeviceCommand Command, string Key)[] StandardKeys =
    [
        (StandardCommands.Up, "UP"), (StandardCommands.Down, "DOWN"), (StandardCommands.Left, "LEFT"), (StandardCommands.Right, "RIGHT"),
        (StandardCommands.Ok, "ENTER"), (StandardCommands.Back, "BACK"), (StandardCommands.Home, "BROWSERHOME"), (StandardCommands.Menu, "MENU"),
        (StandardCommands.PlayPause, "PLAYPAUSE"), (StandardCommands.Stop, "STOP"), (StandardCommands.Next, "NEXT"), (StandardCommands.Previous, "PREVIOUS"),
        (StandardCommands.FastForward, "FASTFORWARD"), (StandardCommands.Rewind, "REWIND"),
        (StandardCommands.VolumeUp, "VOLUMEUP"), (StandardCommands.VolumeDown, "VOLUMEDOWN"), (StandardCommands.Mute, "MUTE"),
        .. StandardCommands.Digits.Select(d => (d, d.Label)),
    ];

    /// <summary>Der Hub hat einen Adapter und bietet ihn nur einmal als Tastatur an.</summary>
    private static int s_active;

    private readonly BluetoothKeyboardOptions _options;
    private readonly Dictionary<string, HidKey> _keys;
    private readonly CancellationTokenSource _disposed = new();
    private volatile IKeyboardLink? _link;
    private volatile bool _hasPairedHost = true;
    private bool _ownsSlot;
    private Task? _loop;

    public BluetoothKeyboardDevice(DeviceContext context, BluetoothKeyboardOptions options)
        : this(context, options, BuildKeys(context.Get(BluetoothKeyboardDriver.KeysKey) ?? BluetoothKeyboardDriver.DefaultKeys, out var extra, out var invalid), extra, invalid)
    {
    }

    private BluetoothKeyboardDevice(
        DeviceContext context, BluetoothKeyboardOptions options,
        Dictionary<string, HidKey> keys, List<DeviceCommand> extraCommands, List<string> invalid)
        : base(context, new DeviceCapabilities(
            PowerControl.None, [], null, [.. StandardKeys.Select(k => k.Command), .. extraCommands], ReportsState: false,
            Pairing: PairingKind.ConfirmOnDevice,
            PairingHint: PairingHint(context.Get(BluetoothKeyboardDriver.NameKey) ?? BluetoothKeyboardDriver.DefaultName, options.PairingWindow),
            CanUnpair: true,
            Keyboard: true))
    {
        _options = options;
        _keys = keys;
        if (invalid.Count > 0)
        {
            Logger.LogWarning("{Name}: unbekannte Tasten ignoriert: {Keys}", Name, string.Join(", ", invalid));
        }
    }

    private static string PairingHint(string name, TimeSpan window) =>
        $"Der Hub ist jetzt {window.TotalSeconds:0} Sekunden lang als „{name}“ auffindbar. Die bisherige Kopplung bleibt, " +
        $"bis sich ein Gerät neu gekoppelt hat.\n\n" +
        $"An der Shield: Einstellungen → Fernbedienungen & Zubehör → Zubehör hinzufügen → „{name}“ wählen. " +
        $"Steht dort noch eine alte „{name}“, diese vorher entfernen.";

    /// <summary>Standardtasten plus „e=EPG, CTRL+C=Kopieren“: Kennung des Befehls ist „Key_“ und die Taste wie eingetragen.</summary>
    internal static Dictionary<string, HidKey> BuildKeys(string text, out List<DeviceCommand> extraCommands, out List<string> invalid)
    {
        var keys = new Dictionary<string, HidKey>(StringComparer.Ordinal);
        foreach (var (command, key) in StandardKeys)
        {
            HidKeys.TryParse(key, out var hidKey);
            keys[command.Id] = hidKey;
        }
        extraCommands = [];
        invalid = [];
        foreach (var entry in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2, StringSplitOptions.TrimEntries);
            if (!HidKeys.TryParse(parts[0], out var hidKey))
            {
                invalid.Add(parts[0]);
                continue;
            }
            var id = "Key_" + parts[0];
            if (keys.TryAdd(id, hidKey))
            {
                extraCommands.Add(new DeviceCommand(id, parts.Length == 2 && parts[1].Length > 0 ? parts[1] : parts[0]));
            }
        }
        return keys;
    }

    public override Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Increment(ref s_active) > 1)
        {
            Interlocked.Decrement(ref s_active);
            throw new InvalidOperationException("Es gibt schon eine Bluetooth-Tastatur, der Hub kann nur eine anbieten");
        }
        _ownsSlot = true;
        UpdateState(s => s with { Connection = ConnectionState.Connecting });
        _loop = Task.Run(() => RunAsync(_disposed.Token));
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            IKeyboardLink? link = null;
            try
            {
                var name = Context.Get(BluetoothKeyboardDriver.NameKey) ?? BluetoothKeyboardDriver.DefaultName;
                link = await _options.Connect(Context.Get(BluetoothKeyboardDriver.AdapterKey), name, message => Logger.LogDebug("{Name}: {Message}", Name, message));
                link.Changed += OnLinkChanged;
                _link = link;
                failures = 0;
                Logger.LogInformation("{Name}: als Tastatur „{Keyboard}“ angemeldet", Name, name);

                while (true)
                {
                    _hasPairedHost = await link.HasPairedHostAsync();
                    OnLinkChanged();
                    await Task.Delay(_options.CheckInterval, ct);
                    if (!await link.IsAliveAsync())
                    {
                        Logger.LogWarning("{Name}: BlueZ kennt die Tastatur nicht mehr (Neustart von bluetooth?), melde neu an", Name);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var level = failures++ == 0 ? LogLevel.Warning : LogLevel.Debug;
                Logger.Log(level, "{Name}: Bluetooth-Tastatur nicht verfügbar: {Message}", Name, ex.Message);
            }
            finally
            {
                _link = null;
                if (link is not null)
                {
                    link.Changed -= OnLinkChanged;
                    await link.DisposeAsync();
                }
                UpdateState(s => s with { Connection = ConnectionState.Disconnected });
            }

            try
            {
                await Task.Delay(failures == 0 ? TimeSpan.Zero : _options.RetryDelay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Verbunden = ein Host hat die HID-Kanäle offen. Koppeln nötig, wenn keiner gekoppelt ist oder er ablehnt.</summary>
    private void OnLinkChanged()
    {
        if (_link is not { } link)
        {
            return;
        }
        var connected = link.IsConnected;
        var before = State;
        UpdateState(s => s with
        {
            Connection = connected ? ConnectionState.Connected : ConnectionState.Disconnected,
            NeedsPairing = !connected && (!_hasPairedHost || link.HostRejects),
        });
        if (before.Connection != State.Connection)
        {
            Logger.LogInformation("{Name}: {State}", Name, connected ? "Gerät verbunden" : "kein Gerät verbunden");
        }
        if (!before.NeedsPairing && State.NeedsPairing)
        {
            Logger.LogInformation("{Name}: {Reason}, bitte koppeln", Name,
                _hasPairedHost ? "das gekoppelte Gerät lehnt die Verbindung ab" : "kein Gerät gekoppelt");
        }
    }

    public override Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        Logger.LogDebug("{Name} > Taste {Command}", Name, commandId);
        return PressAsync(_keys[commandId], ct);
    }

    /// <summary>Durchgereichte Taste einer Fernbedienung mit Tastatur.</summary>
    public Task SendKeyAsync(ushort usage, KeyboardModifiers modifiers, CancellationToken ct)
    {
        Logger.LogDebug("{Name} > Taste 0x{Usage:x2} ({Modifiers})", Name, usage, modifiers);
        return PressAsync(new HidKey(usage, (byte)modifiers), ct);
    }

    private async Task PressAsync(HidKey key, CancellationToken ct)
    {
        var link = _link ?? throw new DeviceUnavailableException($"{Name}: Bluetooth ist nicht bereit (läuft BlueZ?)");
        try
        {
            await link.PressAsync(key, ct);
        }
        catch (InvalidOperationException ex)
        {
            throw new DeviceUnavailableException($"{Name}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Macht den Hub auffindbar und wartet, bis sich ein Host gekoppelt und verbunden hat; erst dann werden ältere
    /// Kopplungen gelöscht. Abbruch (<paramref name="ct"/>) oder Ablauf lassen die bisherige Kopplung bestehen.
    /// </summary>
    public async Task<PairingResult> StartPairingAsync(CancellationToken ct)
    {
        var link = _link ?? throw new DeviceUnavailableException($"{Name}: Bluetooth ist nicht bereit (läuft BlueZ?)");
        var paired = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPaired(string address) => paired.TrySetResult(address);
        link.HostPaired += OnPaired;
        try
        {
            // Die bisherige Kopplung bleibt, bis sich ein Host gekoppelt hat
            await link.StartPairingAsync(_options.PairingWindow);
            OnLinkChanged();
            var address = await paired.Task.WaitAsync(_options.PairingWindow, ct);
            _hasPairedHost = true;
            OnLinkChanged();
            Logger.LogInformation("{Name}: gekoppelt mit {Address}", Name, address);
            return new PairingResult(true, $"gekoppelt ({address})");
        }
        catch (TimeoutException)
        {
            await link.StopPairingAsync();
            throw new DeviceUnavailableException(
                $"{Name}: In {_options.PairingWindow.TotalSeconds:0} Sekunden hat sich kein Gerät gekoppelt. Am Gerät die Zubehörsuche öffnen und erneut versuchen.");
        }
        catch (OperationCanceledException)
        {
            await link.StopPairingAsync();
            throw;
        }
        finally
        {
            link.HostPaired -= OnPaired;
        }
    }

    public Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct) =>
        throw new NotSupportedException($"{Name}: Koppeln ohne Code");

    /// <summary>Meldet dem verbundenen Host das Trennen (er löscht die Kopplung dann auch) und löscht sie im Hub.</summary>
    public async Task UnpairAsync(CancellationToken ct)
    {
        var link = _link ?? throw new DeviceUnavailableException($"{Name}: Bluetooth ist nicht bereit (läuft BlueZ?)");
        await link.UnpairAsync();
        _hasPairedHost = false;
        OnLinkChanged();
        Logger.LogInformation("{Name}: Kopplung aufgehoben", Name);
    }

    public override async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        if (_loop is not null)
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (_ownsSlot)
        {
            _ownsSlot = false;
            Interlocked.Decrement(ref s_active);
        }
        await base.DisposeAsync();
    }
}
