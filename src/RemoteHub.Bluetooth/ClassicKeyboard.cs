using Tmds.DBus.Protocol;

namespace RemoteHub.Bluetooth;

/// <summary>Ein Gerät, das mit der Tastatur gekoppelt oder verbunden ist (z. B. die Shield).</summary>
public sealed record KeyboardHost(string Address, string Name, bool Connected, bool Paired);

/// <summary>Ergebnis eines Verbindungsversuchs zum gekoppelten Host.</summary>
public enum HostConnectResult
{
    Connected,
    AlreadyConnected,

    /// <summary>Kein Host gekoppelt.</summary>
    NotPaired,

    /// <summary>Host nicht erreichbar (aus, außer Reichweite).</summary>
    Unreachable,

    /// <summary>Host lehnt ab, z. B. weil er die Kopplung nicht mehr kennt.</summary>
    Refused,
}

/// <summary>
/// Der Pi als Bluetooth-Tastatur über klassisches Bluetooth (BR/EDR, HID-Profil), wie das Harmony-Gerät
/// „Windows Computer“. Android-TV-Geräte koppeln sie unter „Fernbedienungen &amp; Zubehör“ und bekommen alle
/// Tastaturtasten, auch die, die das Android-TV-Remote-Protokoll nicht durchlässt.
/// <para>
/// Anders als bei BLE gibt es kein Abo, das verloren gehen kann: Nach einem Neustart verbindet sich der Pi
/// selbst wieder mit dem gekoppelten Host (Steuerkanal PSM 17, Interrupt-Kanal PSM 19). BlueZ liefert nur den
/// SDP-Eintrag (ProfileManager1) und den Kopplungs-Agenten; die Kanäle sind eigene L2CAP-Sockets. Dafür muss
/// das BlueZ-Plugin „input“ aus sein, es belegt sonst PSM 17 und 19.
/// </para>
/// </summary>
public sealed class ClassicKeyboard : IPathMethodHandler, IAsyncDisposable
{
    private const string Root = "/org/remotehub";
    private const string AgentPath = Root + "/agent";
    private const string ProfilePath = Root + "/hid";
    private static readonly TimeSpan KeyHold = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>So lange wartet ein vom Host geöffneter Steuerkanal auf den Interrupt-Kanal.</summary>
    private static readonly TimeSpan InterruptWait = TimeSpan.FromSeconds(10);

    /// <summary>Wartezeiten zwischen Verbindungsversuchen, wenn der Host nicht erreichbar ist.</summary>
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>Nach so vielen Ablehnungen in Folge gilt die Kopplung als ungültig.</summary>
    private const int MaxRefusals = 3;

    private readonly DBusConnection _bus;
    private readonly string _adapterPath;
    private readonly string _adapterAddress;
    private readonly string _name;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Lock _gate = new();
    private L2capSocket? _controlListener;
    private L2capSocket? _interruptListener;
    private Task? _maintain;
    private HidSession? _session;
    private (L2capSocket Socket, DateTime Since)? _pendingControl;
    private string? _serviceOwner;
    private bool _agentRegistered;
    private bool _profileRegistered;
    private DateTime _pairingUntil;
    private int _refusals;

    // Im Kopplungsmodus: vorher gekoppelte Hosts und solche, die sich dabei erneut gekoppelt haben (unter _gate)
    private HashSet<string> _pairedBefore = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _repaired = new(StringComparer.OrdinalIgnoreCase);

    private ClassicKeyboard(DBusConnection bus, string adapterPath, string adapterAddress, string name, Action<string> log)
    {
        _bus = bus;
        _adapterPath = adapterPath;
        _adapterAddress = adapterAddress;
        _name = name;
        _log = log;
    }

    public string Path => Root;

    public bool HandlesChildPaths => true;

    /// <summary>Steuer- und Interrupt-Kanal zu einem Host sind offen: Tasten kommen an.</summary>
    public bool IsConnected => _session is { IsOpen: true };

    /// <summary>Adresse des verbundenen Hosts.</summary>
    public string? HostAddress => _session is { IsOpen: true } session ? session.Address : null;

    /// <summary>Der Pi ist gerade auffindbar und wartet auf einen neuen Host (<see cref="StartPairingAsync"/>).</summary>
    public bool IsPairing => DateTime.UtcNow < _pairingUntil;

    /// <summary>Der gekoppelte Host lehnt Verbindungen ab (Kopplung dort vermutlich gelöscht): neu koppeln.</summary>
    public bool HostRejects => _refusals >= MaxRefusals;

    /// <summary>Verbindung, Kopplungsmodus oder Ablehnung haben sich geändert.</summary>
    public event Action? Changed;

    /// <summary>Ein Host hat sich im Kopplungsmodus neu oder erneut gekoppelt und verbunden (Adresse).</summary>
    public event Action<string>? HostPaired;

    /// <summary>
    /// Verbindet sich mit BlueZ, schaltet den Adapter ein, meldet Agent und SDP-Eintrag an und lauscht auf
    /// PSM 17 und 19. Danach hält die Tastatur selbst die Verbindung zum gekoppelten Host.
    /// <paramref name="adapterName"/> z. B. „hci0“, sonst der erste Adapter.
    /// </summary>
    public static async Task<ClassicKeyboard> StartAsync(string? adapterName, string name, Action<string> log)
    {
        var address = DBusAddress.System ?? throw new InvalidOperationException("Kein System-D-Bus gefunden");
        var bus = new DBusConnection(address);
        ClassicKeyboard? keyboard = null;
        try
        {
            await bus.ConnectAsync();
            var adapter = await FindAdapterAsync(bus, adapterName, log);
            var adapterAddress = adapter.GetString(BlueZClient.AdapterInterface, "Address")
                ?? throw new InvalidOperationException($"Adapter {adapter.Path} ohne Adresse");
            keyboard = new ClassicKeyboard(bus, adapter.Path, adapterAddress, name, log);
            await keyboard.RegisterAsync();
            return keyboard;
        }
        catch
        {
            if (keyboard is not null)
            {
                await keyboard.DisposeAsync();
            }
            else
            {
                bus.Dispose();
            }
            throw;
        }
    }

    private static async Task<BlueZObject> FindAdapterAsync(DBusConnection bus, string? adapterName, Action<string> log)
    {
        var objects = await BlueZClient.GetManagedObjectsAsync(bus);
        var adapters = objects.Where(o => o.Has(BlueZClient.AdapterInterface)).ToList();
        foreach (var adapter in adapters)
        {
            log($"Adapter {adapter.Path}: {adapter.GetString(BlueZClient.AdapterInterface, "Address")}, " +
                $"„{adapter.GetString(BlueZClient.AdapterInterface, "Name")}“, eingeschaltet: {adapter.GetBool(BlueZClient.AdapterInterface, "Powered")}");
        }
        var selected = adapterName is null
            ? adapters.FirstOrDefault()
            : adapters.FirstOrDefault(a => a.Path.EndsWith("/" + adapterName, StringComparison.Ordinal));
        return selected ?? throw new InvalidOperationException(adapters.Count == 0
            ? "BlueZ kennt keinen Bluetooth-Adapter (bluetoothctl list)"
            : $"Adapter {adapterName} nicht gefunden");
    }

    private async Task RegisterAsync()
    {
        _bus.AddMethodHandler(this);
        await SetAdapterAsync("Powered", VariantValue.Bool(true));
        // Unter diesem Namen erscheint der Pi bei der Gerätesuche
        await SetAdapterAsync("Alias", VariantValue.String(_name));
        // Auffindbar und koppelbar nur im Kopplungsmodus. Gekoppelte Hosts brauchen beides nicht, der Pi verbindet
        // sich selbst; Fremde können sich so nicht unbemerkt koppeln.
        await SetAdapterAsync("Discoverable", VariantValue.Bool(false));
        await SetAdapterAsync("Pairable", VariantValue.Bool(false));

        await BlueZClient.CallAsync(_bus, "/org/bluez", "org.bluez.AgentManager1", "RegisterAgent", AgentPath, "NoInputNoOutput");
        _agentRegistered = true;
        try
        {
            await BlueZClient.CallAsync(_bus, "/org/bluez", "org.bluez.AgentManager1", "RequestDefaultAgent", AgentPath);
        }
        catch (DBusErrorReplyException ex)
        {
            _log($"Hinweis: Agent nicht als Standard gesetzt ({ex.Message})");
        }

        await BlueZClient.CallAsync(_bus, "/org/bluez", "org.bluez.ProfileManager1", "RegisterProfile", ProfilePath, HidProtocol.HidUuid,
            new Dictionary<string, VariantValue>
            {
                ["ServiceRecord"] = VariantValue.String(HidProtocol.ServiceRecord(_name)),
                ["Role"] = VariantValue.String("server"),
                ["RequireAuthentication"] = VariantValue.Bool(true),
                ["RequireAuthorization"] = VariantValue.Bool(false),
            });
        _profileRegistered = true;
        _serviceOwner = await BlueZClient.GetServiceOwnerAsync(_bus);

        _controlListener = L2capSocket.Listen(_adapterAddress, HidProtocol.ControlPsm);
        _interruptListener = L2capSocket.Listen(_adapterAddress, HidProtocol.InterruptPsm);
        new Thread(ListenLoop) { IsBackground = true, Name = "HID-Listener" }.Start();
        _maintain = Task.Run(() => MaintainAsync(_stop.Token));
        _log($"Tastatur „{_name}“ angemeldet über {_adapterPath} ({_adapterAddress})");
    }

    /// <summary>
    /// Kennt BlueZ die Anmeldung noch? Nach einem Neustart von bluetoothd (neuer Besitzer des Namens org.bluez)
    /// sind Agent und SDP-Eintrag weg, dann muss die Tastatur neu gestartet werden.
    /// </summary>
    public async Task<bool> IsRegisteredAsync() => await BlueZClient.GetServiceOwnerAsync(_bus) == _serviceOwner;

    private Task SetAdapterAsync(string property, VariantValue value) =>
        BlueZClient.SetPropertyAsync(_bus, _adapterPath, BlueZClient.AdapterInterface, property, value);

    // ---------- Verbindungen ----------

    private void ListenLoop()
    {
        var listeners = new[] { _controlListener!, _interruptListener! };
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var ready = L2capSocket.WaitAny(listeners, 1000);
                if (ready[0] && _controlListener!.TryAccept() is { } control)
                {
                    OnIncomingControl(control);
                }
                if (ready[1] && _interruptListener!.TryAccept() is { } interrupt)
                {
                    OnIncomingInterrupt(interrupt);
                }
                ExpirePendingControl();
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log($"Fehler beim Annehmen einer Verbindung: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private void OnIncomingControl(L2capSocket control)
    {
        _log($"Host {control.RemoteAddress} öffnet den Steuerkanal");
        lock (_gate)
        {
            _pendingControl?.Socket.Dispose();
            _pendingControl = (control, DateTime.UtcNow);
        }
    }

    private void OnIncomingInterrupt(L2capSocket interrupt)
    {
        L2capSocket? control;
        lock (_gate)
        {
            control = _pendingControl is { } pending && pending.Socket.RemoteAddress == interrupt.RemoteAddress ? pending.Socket : null;
            if (control is not null)
            {
                _pendingControl = null;
            }
        }
        if (control is null)
        {
            _log($"Host {interrupt.RemoteAddress} öffnet den Interrupt-Kanal ohne Steuerkanal, abgelehnt");
            interrupt.Dispose();
            return;
        }
        OpenSession(interrupt.RemoteAddress!, control, interrupt, "vom Host aufgebaut");
    }

    private void ExpirePendingControl()
    {
        lock (_gate)
        {
            if (_pendingControl is { } pending && DateTime.UtcNow - pending.Since > InterruptWait)
            {
                _log($"Host {pending.Socket.RemoteAddress} hat keinen Interrupt-Kanal geöffnet, Steuerkanal geschlossen");
                pending.Socket.Dispose();
                _pendingControl = null;
            }
        }
    }

    private void OpenSession(string address, L2capSocket control, L2capSocket interrupt, string how)
    {
        var session = new HidSession(address, control, interrupt, _log);
        session.Closed += OnSessionClosed;
        session.Unplugged += OnSessionUnplugged;
        HidSession? previous;
        lock (_gate)
        {
            previous = _session;
            _session = session;
        }
        previous?.Close("durch neue Verbindung ersetzt");
        _refusals = 0;
        session.Start();
        _log($"Verbunden mit {address} ({how})");

        // Ein schon gekoppelter Host, der sich nur wieder verbindet, beendet den Kopplungsmodus nicht
        var paired = IsPairing && IsNewPairing(address);
        if (paired)
        {
            _pairingUntil = default;
            _ = EndPairingModeAsync();
        }
        Changed?.Invoke();
        if (paired)
        {
            HostPaired?.Invoke(address);
            _ = RemoveOtherHostsAsync(address);
        }
    }

    private bool IsNewPairing(string address)
    {
        lock (_gate)
        {
            return !_pairedBefore.Contains(address) || _repaired.Contains(address);
        }
    }

    private void OnSessionClosed(HidSession session, string reason)
    {
        _log($"Verbindung zu {session.Address} beendet: {reason}");
        lock (_gate)
        {
            if (_session == session)
            {
                _session = null;
            }
        }
        Changed?.Invoke();
    }

    private void OnSessionUnplugged(HidSession session) => _ = RemoveHostAsync(session.Address);

    /// <summary>
    /// Baut die Verbindung zum gekoppelten Host auf (wie eine Tastatur nach dem Einschalten). Bei mehreren
    /// gekoppelten Hosts der Reihe nach; mit <paramref name="only"/> nur zu diesem, auch wenn ein anderer verbunden ist.
    /// </summary>
    public async Task<HostConnectResult> ConnectAsync(CancellationToken ct, string? only = null)
    {
        bool Done() => only is null ? IsConnected : string.Equals(HostAddress, only, StringComparison.OrdinalIgnoreCase);
        if (Done())
        {
            return HostConnectResult.AlreadyConnected;
        }
        await _connectLock.WaitAsync(ct);
        try
        {
            if (Done())
            {
                return HostConnectResult.AlreadyConnected;
            }
            var hosts = (await GetHostsAsync())
                .Where(h => h.Paired && (only is null || string.Equals(h.Address, only, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (hosts.Count == 0)
            {
                return HostConnectResult.NotPaired;
            }
            var result = HostConnectResult.Unreachable;
            foreach (var host in hosts)
            {
                L2capSocket? control = null;
                try
                {
                    control = await L2capSocket.ConnectAsync(_adapterAddress, host.Address, HidProtocol.ControlPsm, ConnectTimeout, ct);
                    var interrupt = await L2capSocket.ConnectAsync(_adapterAddress, host.Address, HidProtocol.InterruptPsm, ConnectTimeout, ct);
                    OpenSession(host.Address, control, interrupt, "vom Pi aufgebaut");
                    return HostConnectResult.Connected;
                }
                catch (BluetoothSocketException ex)
                {
                    control?.Dispose();
                    _log($"Verbindung zu {host.Name} ({host.Address}) nicht möglich: {ex.Message}");
                    if (!ex.IsUnreachable)
                    {
                        result = HostConnectResult.Refused;
                    }
                }
            }
            if (result == HostConnectResult.Refused && ++_refusals == MaxRefusals)
            {
                _log("Der Host lehnt die Verbindung wiederholt ab; vermutlich kennt er die Kopplung nicht mehr. Bitte neu koppeln.");
                Changed?.Invoke();
            }
            return result;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>
    /// Hält die Verbindung: Ist kein Host verbunden, aber einer gekoppelt, verbindet sich der Pi mit wachsenden
    /// Pausen neu. Lehnt der Host wiederholt ab, wird nicht mehr von selbst versucht (nur noch beim Tastendruck).
    /// Im Kopplungsmodus: Koppelt sich ein Host, ohne die Kanäle selbst zu öffnen, verbindet sich der Pi.
    /// </summary>
    private async Task MaintainAsync(CancellationToken ct)
    {
        var attempt = 0;
        var pairedWithoutConnection = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var delay = TimeSpan.FromSeconds(2);
                if (IsPairing)
                {
                    attempt = 0;
                    var fresh = (await GetHostsAsync()).FirstOrDefault(h => h.Paired && IsNewPairing(h.Address));
                    pairedWithoutConnection = fresh is not null
                        && !string.Equals(HostAddress, fresh.Address, StringComparison.OrdinalIgnoreCase)
                        ? pairedWithoutConnection + 1 : 0;
                    if (fresh is not null && pairedWithoutConnection >= 3)
                    {
                        _log("Host gekoppelt, hat aber keine Verbindung geöffnet; der Pi verbindet sich selbst");
                        pairedWithoutConnection = 0;
                        await ConnectAsync(ct, fresh.Address);
                    }
                }
                else if (!IsConnected && !HostRejects)
                {
                    var result = await ConnectAsync(ct);
                    if (result is HostConnectResult.Unreachable or HostConnectResult.Refused)
                    {
                        delay = RetryDelays[Math.Min(attempt++, RetryDelays.Length - 1)];
                    }
                    else if (result == HostConnectResult.NotPaired)
                    {
                        delay = TimeSpan.FromSeconds(5);
                    }
                    else
                    {
                        attempt = 0;
                    }
                }
                else
                {
                    attempt = 0;
                }
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log($"Fehler beim Verbinden: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    // ---------- Koppeln ----------

    /// <summary>
    /// Kopplungsmodus: macht den Pi für <paramref name="duration"/> auffindbar und koppelbar. Bestehende Kopplungen
    /// bleiben, bis sich ein Host neu gekoppelt und verbunden hat (<see cref="HostPaired"/>), dann werden die übrigen
    /// gelöscht. Abbruch oder Ablauf ändern also nichts, die bisherige Verbindung läuft weiter.
    /// <para>
    /// Hat ein Host die Kopplung vergessen, der Pi aber nicht, koppelt er erneut: BlueZ fragt dann den Agenten
    /// (<c>RequestAuthorization</c>, nur mit „JustWorksRepairing = confirm“ in <c>main.conf</c>, <c>install.sh</c>),
    /// der das nur im Kopplungsmodus erlaubt. Mit „never“ lehnt BlueZ ab; dann vorher die Kopplung aufheben.
    /// </para>
    /// </summary>
    public async Task StartPairingAsync(TimeSpan duration)
    {
        var before = (await GetHostsAsync()).Where(h => h.Paired).Select(h => h.Address);
        lock (_gate)
        {
            _pairedBefore = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
            _repaired.Clear();
        }
        _refusals = 0;
        await SetAdapterAsync("PairableTimeout", VariantValue.UInt32((uint)duration.TotalSeconds));
        await SetAdapterAsync("Pairable", VariantValue.Bool(true));
        await SetAdapterAsync("DiscoverableTimeout", VariantValue.UInt32((uint)duration.TotalSeconds));
        await SetAdapterAsync("Discoverable", VariantValue.Bool(true));
        _pairingUntil = DateTime.UtcNow + duration;
        _log($"Kopplungsmodus für {duration.TotalSeconds:0} s: „{_name}“ ist auffindbar");
        Changed?.Invoke();
    }

    public async Task StopPairingAsync()
    {
        if (_pairingUntil == default)
        {
            return;
        }
        _pairingUntil = default;
        await EndPairingModeAsync();
        Changed?.Invoke();
    }

    private async Task EndPairingModeAsync()
    {
        try
        {
            await SetAdapterAsync("Discoverable", VariantValue.Bool(false));
            await SetAdapterAsync("Pairable", VariantValue.Bool(false));
        }
        catch (Exception ex)
        {
            _log($"Kopplungsmodus nicht beendet: {ex.Message}");
        }
    }

    /// <summary>
    /// Hebt die Kopplung auf: meldet dem verbundenen Host „Virtual Cable Unplug“ (er löscht die Kopplung dann
    /// ebenfalls) und löscht alle Kopplungen auf dem Pi.
    /// </summary>
    public async Task UnpairAsync()
    {
        var session = _session;
        if (session is { IsOpen: true })
        {
            try
            {
                session.SendControl(HidProtocol.VirtualCableUnplug);
                await Task.Delay(300);
            }
            catch (Exception ex)
            {
                _log($"Abmelden beim Host nicht möglich: {ex.Message}");
            }
            session.Close("Kopplung aufgehoben");
        }
        await RemovePairedHostsAsync();
        _refusals = 0;
        Changed?.Invoke();
    }

    private void CloseSession(string reason)
    {
        HidSession? session;
        lock (_gate)
        {
            session = _session;
        }
        session?.Close(reason);
    }

    private async Task RemovePairedHostsAsync()
    {
        foreach (var host in (await GetHostsAsync()).Where(h => h.Paired))
        {
            await RemoveHostAsync(host.Address);
        }
    }

    /// <summary>Nach dem Koppeln: Die Tastatur gehört zu einem Host, ältere Kopplungen werden gelöscht.</summary>
    private async Task RemoveOtherHostsAsync(string keep)
    {
        try
        {
            foreach (var host in (await GetHostsAsync()).Where(h => h.Paired && !string.Equals(h.Address, keep, StringComparison.OrdinalIgnoreCase)))
            {
                await RemoveHostAsync(host.Address);
            }
        }
        catch (Exception ex)
        {
            _log($"Alte Kopplungen nicht gelöscht: {ex.Message}");
        }
    }

    private async Task RemoveHostAsync(string address)
    {
        try
        {
            var objects = await BlueZClient.GetManagedObjectsAsync(_bus);
            var device = objects.FirstOrDefault(o => o.Has(BlueZClient.DeviceInterface) && o.Path.StartsWith(_adapterPath + "/", StringComparison.Ordinal)
                && string.Equals(o.GetString(BlueZClient.DeviceInterface, "Address"), address, StringComparison.OrdinalIgnoreCase));
            if (device is not null)
            {
                await BlueZClient.CallAsync(_bus, _adapterPath, BlueZClient.AdapterInterface, "RemoveDevice", device.Path);
                _log($"Kopplung mit {device.GetString(BlueZClient.DeviceInterface, "Alias")} ({address}) gelöscht");
            }
        }
        catch (Exception ex)
        {
            _log($"Kopplung mit {address} nicht gelöscht: {ex.Message}");
        }
    }

    /// <summary>Geräte, die BlueZ an diesem Adapter kennt und die gekoppelt oder verbunden sind.</summary>
    public async Task<List<KeyboardHost>> GetHostsAsync()
    {
        var objects = await BlueZClient.GetManagedObjectsAsync(_bus);
        return objects
            .Where(o => o.Has(BlueZClient.DeviceInterface) && o.Path.StartsWith(_adapterPath + "/", StringComparison.Ordinal))
            .Select(o => new KeyboardHost(
                o.GetString(BlueZClient.DeviceInterface, "Address") ?? "?",
                o.GetString(BlueZClient.DeviceInterface, "Alias") ?? o.GetString(BlueZClient.DeviceInterface, "Name") ?? "?",
                o.GetBool(BlueZClient.DeviceInterface, "Connected"),
                o.GetBool(BlueZClient.DeviceInterface, "Paired")))
            .Where(h => h.Connected || h.Paired)
            .ToList();
    }

    // ---------- Tasten senden ----------

    /// <summary>
    /// Schickt einen Tastendruck. Ist kein Host verbunden, wird zuerst die Verbindung aufgebaut.
    /// Das Loslassen geht immer raus, auch bei Abbruch, sonst „klemmt“ die Taste beim Host.
    /// </summary>
    public async Task PressAsync(HidKey key, CancellationToken ct = default)
    {
        var session = _session;
        if (session is not { IsOpen: true })
        {
            var result = await ConnectAsync(ct);
            session = _session;
            if (session is not { IsOpen: true })
            {
                throw new InvalidOperationException(result switch
                {
                    HostConnectResult.NotPaired => "Kein Gerät gekoppelt",
                    HostConnectResult.Refused => "Das gekoppelte Gerät lehnt die Verbindung ab (Kopplung dort gelöscht?), bitte neu koppeln",
                    _ => "Das gekoppelte Gerät ist nicht erreichbar",
                });
            }
        }

        await _sendLock.WaitAsync(ct);
        try
        {
            var boot = session.State.BootProtocol;
            var down = HidProtocol.InputReport(key, pressed: true, boot)
                ?? throw new InvalidOperationException("Medientasten gehen im Boot-Protokoll nicht");
            session.SendInput(down);
            try
            {
                await Task.Delay(KeyHold, CancellationToken.None);
            }
            finally
            {
                session.SendInput(HidProtocol.InputReport(key, pressed: false, boot)!);
            }
        }
        catch (Exception ex) when (ex is BluetoothSocketException or ObjectDisposedException)
        {
            session.Close($"Senden fehlgeschlagen: {ex.Message}");
            throw new InvalidOperationException("Verbindung zum Gerät verloren, bitte erneut versuchen", ex);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Tippt Text nach US-Belegung; nicht abbildbare Zeichen werden übersprungen.</summary>
    public async Task TypeAsync(string text, CancellationToken ct = default)
    {
        foreach (var c in text)
        {
            if (HidKeys.TryParseChar(c, out var key))
            {
                await PressAsync(key, ct);
                await Task.Delay(KeyHold, ct);
            }
        }
    }

    // ---------- Aufrufe von BlueZ ----------

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        var member = request.MemberAsString ?? "";
        try
        {
            switch (request.InterfaceAsString)
            {
                case "org.bluez.Agent1":
                    HandleAgent(context, member);
                    break;
                case "org.bluez.Profile1" when member == "NewConnection":
                    // Kommt nicht vor: Das Profil hat keinen PSM bei BlueZ, die Kanäle sind eigene Sockets
                    context.ReplyError("org.bluez.Error.NotSupported", "Kanäle laufen über eigene Sockets");
                    break;
                case "org.bluez.Profile1":
                    _log($"BlueZ: Profil {member}");
                    ReplyEmpty(context);
                    break;
                default:
                    context.ReplyUnknownMethodError();
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!context.ReplySent && !context.NoReplyExpected)
            {
                context.ReplyError("org.bluez.Error.Failed", ex.Message);
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Just Works: alles bestätigen, nichts anzeigen.</summary>
    private void HandleAgent(MethodContext context, string member)
    {
        switch (member)
        {
            case "RequestPinCode":
                ReplyString(context, "0000");
                break;
            case "RequestPasskey":
                ReplyUInt32(context, 0);
                break;
            case "RequestAuthorization":
                // Ein schon gekoppelter Host koppelt erneut (JustWorksRepairing = confirm)
                var device = context.Request.GetBodyReader().ReadObjectPathAsString();
                var address = AddressOf(device);
                if (IsPairing)
                {
                    lock (_gate)
                    {
                        _repaired.Add(address);
                    }
                    _log($"Kopplung: {address} koppelt erneut");
                    ReplyEmpty(context);
                }
                else
                {
                    _log($"Kopplung: {address} wollte erneut koppeln, abgelehnt (kein Kopplungsmodus)");
                    context.ReplyError("org.bluez.Error.Rejected", "Kein Kopplungsmodus");
                }
                break;
            case "Cancel":
                _log("Kopplung abgebrochen");
                ReplyEmpty(context);
                break;
            case "Release":
                _log("BlueZ hat den Agenten freigegeben");
                ReplyEmpty(context);
                break;
            default:
                _log($"Kopplung: {member} bestätigt");
                ReplyEmpty(context);
                break;
        }
    }

    /// <summary>„/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF“ → „AA:BB:CC:DD:EE:FF“.</summary>
    internal static string AddressOf(string devicePath)
    {
        var name = devicePath[(devicePath.LastIndexOf('/') + 1)..];
        return name.StartsWith("dev_", StringComparison.Ordinal) ? name[4..].Replace('_', ':') : name;
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected)
        {
            return;
        }
        using var writer = context.CreateReplyWriter(null!);
        context.Reply(writer.CreateMessage());
    }

    private static void ReplyString(MethodContext context, string value)
    {
        using var writer = context.CreateReplyWriter("s");
        writer.WriteString(value);
        context.Reply(writer.CreateMessage());
    }

    private static void ReplyUInt32(MethodContext context, uint value)
    {
        using var writer = context.CreateReplyWriter("u");
        writer.WriteUInt32(value);
        context.Reply(writer.CreateMessage());
    }

    // ---------- Aufräumen ----------

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_maintain is not null)
        {
            await _maintain.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        CloseSession("Tastatur beendet");
        lock (_gate)
        {
            _pendingControl?.Socket.Dispose();
            _pendingControl = null;
        }
        _controlListener?.Dispose();
        _interruptListener?.Dispose();
        if (_pairingUntil != default)
        {
            await EndPairingModeAsync();
        }
        foreach (var (registered, iface, member, path) in new[]
        {
            (_profileRegistered, "org.bluez.ProfileManager1", "UnregisterProfile", ProfilePath),
            (_agentRegistered, "org.bluez.AgentManager1", "UnregisterAgent", AgentPath),
        })
        {
            if (!registered)
            {
                continue;
            }
            try
            {
                await BlueZClient.CallAsync(_bus, "/org/bluez", iface, member, path);
            }
            catch (DBusErrorReplyException)
            {
            }
        }
        _bus.Dispose();
    }
}
