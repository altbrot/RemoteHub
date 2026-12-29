using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.WebOs;

/// <summary>Zeitwerte und Abhängigkeiten nach außen; Tests ersetzen sie.</summary>
internal sealed record WebOsOptions
{
    public static WebOsOptions Default { get; } = new();

    /// <summary>Neuere Firmware erzwingt wss:// auf 3001, ältere kann nur ws:// auf 3000.</summary>
    public Func<string, IReadOnlyList<Uri>> Endpoints { get; init; } =
        host => [new Uri($"wss://{host}:3001"), new Uri($"ws://{host}:3000")];

    public Func<string, CancellationToken, Task> WakeOnLan { get; init; } =
        (mac, ct) => Core.Network.WakeOnLan.SendAsync(mac, null, ct);

    /// <summary>Der erste TLS-Aufbau dauert auf dem Pi ca. 1 s (mit ReadyToRun).</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>So lange zeigt der TV die Kopplungsanfrage.</summary>
    public TimeSpan PairingTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Abfrage des Einschaltzustands, damit eine tote Verbindung auffällt.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(60);

    public IReadOnlyList<TimeSpan> Backoff { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    /// <summary>Nach Wake-on-LAN so lange in kurzen Abständen verbinden, bis der TV antwortet.</summary>
    public TimeSpan WakeWindow { get; init; } = TimeSpan.FromSeconds(40);

    public TimeSpan WakeRetry { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan BackoffFor(int attempt) => Backoff[Math.Min(attempt, Backoff.Count - 1)];
}

/// <summary>
/// Ein LG-TV: hält die SSAP-Verbindung, abonniert Einschaltzustand, Lautstärke und Vordergrund-App
/// (daraus der Eingang) und schickt Befehle. Ohne gültigen client-key verbindet er sich nicht von selbst,
/// damit der TV nicht ständig nachfragt; gekoppelt wird über <see cref="StartPairingAsync"/>.
/// </summary>
internal sealed partial class WebOsDevice : DeviceBase, IPairableDevice
{
    private const string PowerStateUri = "ssap://com.webos.service.tvpower/power/getPowerState";

    /// <summary>Tasten über den Pointer-Socket bzw. SSAP-Aufrufe. Power und Mute hängen vom Zustand ab.</summary>
    private static readonly Dictionary<string, (DeviceCommand Command, string? Button, string? Uri)> FixedCommands =
        new (DeviceCommand Command, string? Button, string? Uri)[]
        {
            (StandardCommands.VolumeUp, null, "ssap://audio/volumeUp"),
            (StandardCommands.VolumeDown, null, "ssap://audio/volumeDown"),
            (StandardCommands.Up, "UP", null),
            (StandardCommands.Down, "DOWN", null),
            (StandardCommands.Left, "LEFT", null),
            (StandardCommands.Right, "RIGHT", null),
            (StandardCommands.Ok, "ENTER", null),
            (StandardCommands.Back, "BACK", null),
            (StandardCommands.Home, "HOME", null),
            (StandardCommands.Menu, "MENU", null),
            (StandardCommands.Exit, "EXIT", null),
            (StandardCommands.Info, "INFO", null),
            (StandardCommands.ChannelUp, "CHANNELUP", null),
            (StandardCommands.ChannelDown, "CHANNELDOWN", null),
            (StandardCommands.Red, "RED", null),
            (StandardCommands.Green, "GREEN", null),
            (StandardCommands.Yellow, "YELLOW", null),
            (StandardCommands.Blue, "BLUE", null),
            (StandardCommands.Play, null, "ssap://media.controls/play"),
            (StandardCommands.Pause, null, "ssap://media.controls/pause"),
            (StandardCommands.Stop, null, "ssap://media.controls/stop"),
            (StandardCommands.Rewind, null, "ssap://media.controls/rewind"),
            (StandardCommands.FastForward, null, "ssap://media.controls/fastForward"),
        }.ToDictionary(c => c.Command.Id);

    /// <summary>Bis der TV seine Liste liefert (und solange er aus ist), damit Szenen einen Eingang wählen können.</summary>
    private static readonly DeviceInput[] DefaultInputs =
        [new("HDMI_1", "HDMI 1"), new("HDMI_2", "HDMI 2"), new("HDMI_3", "HDMI 3"), new("HDMI_4", "HDMI 4")];

    /// <summary>Der Startbildschirm ist eine eigene App, aber kein Startpunkt. Gewählt wird er mit der HOME-Taste.</summary>
    private const string HomeApp = "com.webos.app.home";

    private static readonly DeviceInput HomeInput = new(HomeApp, "Startseite");

    private readonly WebOsOptions _options;
    private readonly string _host;
    private readonly string? _mac;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _gate = new();
    private Dictionary<string, string> _inputByApp = new(StringComparer.Ordinal);
    private IReadOnlyList<DeviceInput> _hdmiInputs = DefaultInputs;
    private IReadOnlyList<DeviceInput> _appInputs = [HomeInput];
    private volatile string? _clientKey;
    private volatile bool _pairingRequired;
    private WebOsSession? _session;
    private volatile string? _rawPowerState;
    private volatile bool _preferPlain;
    private long _fastUntil;
    private Task? _loop;

    public WebOsDevice(DeviceContext context, WebOsOptions options) : base(context, BuildCapabilities([.. DefaultInputs, HomeInput], 100))
    {
        _options = options;
        _host = context.Get(WebOsDriver.HostKey) ?? "";
        _mac = context.Get(WebOsDriver.MacKey);
        _clientKey = context.Get(WebOsDriver.ClientKeyKey);
    }

    private static DeviceCapabilities BuildCapabilities(IReadOnlyList<DeviceInput> inputs, decimal maxVolume) => new(
        PowerControl.Discrete,
        inputs,
        new VolumeRange(0, maxVolume, 1),
        [StandardCommands.Power, StandardCommands.Mute, .. FixedCommands.Values.Select(c => c.Command)],
        ReportsState: true,
        PairingKind.ConfirmOnDevice);

    private WebOsSession? Session
    {
        get { lock (_gate) return _session; }
        set { lock (_gate) _session = value; }
    }

    public override Task StartAsync(CancellationToken ct)
    {
        UpdateState(s => s with
        {
            Connection = _clientKey is null ? ConnectionState.Disconnected : ConnectionState.Connecting,
            NeedsPairing = _clientKey is null,
        });
        _loop ??= Task.Run(() => RunAsync(_disposed.Token));
        return Task.CompletedTask;
    }

    // ---------- Verbindung ----------

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            if (_clientKey is null || _pairingRequired)
            {
                UpdateState(s => s with { Connection = ConnectionState.Disconnected, NeedsPairing = true });
                if (!await WaitForWakeAsync(Timeout.InfiniteTimeSpan, ct))
                {
                    break;
                }
                continue;
            }

            WebOsSession? session = null;
            var connected = false;
            try
            {
                session = await WebOsSession.ConnectAsync(OrderedEndpoints(), _options.ConnectTimeout, ct);
                _preferPlain = session.Uri.Scheme == "ws";
                await session.RegisterAsync(_clientKey, promptTimeout: null, _options.RequestTimeout, ct);
                Session = session;
                connected = true;
                attempt = 0;
                Interlocked.Exchange(ref _fastUntil, 0);
                Logger.LogInformation("{Name}: verbunden über {Uri}", Name, session.Uri);
                // Verbunden heißt meist: TV ist an. Mit „Quick Start+“ bleibt die Verbindung auch im Standby,
                // das meldet dann das Abo des Einschaltzustands.
                UpdateState(s => s with { Connection = ConnectionState.Connected, NeedsPairing = false, Power = PowerState.On });

                await SubscribeAsync(session, ct);
                await LoadInputsAsync(session, ct);
                var reason = await KeepAliveAsync(session, ct);
                Logger.LogInformation("{Name}: Verbindung beendet ({Reason})", Name, reason?.Message ?? "ohne Grund");
            }
            catch (WebOsPairingRequiredException)
            {
                Logger.LogWarning("{Name}: der TV kennt den Schlüssel nicht (mehr), bitte neu koppeln", Name);
                _pairingRequired = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Ein ausgeschalteter TV ist der Normalfall, deshalb nur beim ersten Fehlschlag warnen
                var level = connected || attempt == 0 ? LogLevel.Warning : LogLevel.Debug;
                Logger.Log(level, "{Name}: keine Verbindung zum TV: {Message}", Name, ex.Message);
            }
            finally
            {
                Session = null;
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
                UpdateState(s => s with
                {
                    Connection = ConnectionState.Disconnected,
                    // Nicht erreichbar heißt beim TV fast immer: aus
                    Power = s.NeedsPairing || _pairingRequired ? s.Power : PowerState.Off,
                });
            }

            var delay = Now() < Interlocked.Read(ref _fastUntil) ? _options.WakeRetry : _options.BackoffFor(attempt++);
            if (!await WaitForWakeAsync(delay, ct))
            {
                break;
            }
        }
    }

    private IReadOnlyList<Uri> OrderedEndpoints()
    {
        var endpoints = _options.Endpoints(_host);
        // Wie aiowebostv: zuerst das Schema, das zuletzt funktioniert hat
        return _preferPlain ? [.. endpoints.OrderByDescending(u => u.Scheme == "ws")] : endpoints;
    }

    /// <summary>Wartet die Zeit ab oder bis <see cref="Wake"/> kommt. false bei Abbruch.</summary>
    private async Task<bool> WaitForWakeAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await _wake.WaitAsync(delay, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();

    private async Task<Exception?> KeepAliveAsync(WebOsSession session, CancellationToken ct)
    {
        while (true)
        {
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var tick = Task.Delay(_options.KeepAlive, delay.Token);
            if (await Task.WhenAny(session.Closed, tick) == session.Closed)
            {
                await delay.CancelAsync();
                return await session.Closed;
            }
            await tick;
            // Wirft bei toter Verbindung, dann baut die Schleife neu auf
            ApplyPower(await session.RequestAsync(PowerStateUri, null, _options.RequestTimeout, ct));
        }
    }

    private async Task SubscribeAsync(WebOsSession session, CancellationToken ct)
    {
        await session.SubscribeAsync(PowerStateUri, Guard(ApplyPower), ct);
        await session.SubscribeAsync("ssap://audio/getVolume", Guard(ApplyVolume), ct);
        await session.SubscribeAsync("ssap://com.webos.applicationManager/getForegroundAppInfo", Guard(ApplyForegroundApp), ct);
    }

    private Action<JsonNode> Guard(Action<JsonNode> handler) => payload =>
    {
        try
        {
            handler(payload);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "{Name}: unerwartete Meldung vom TV: {Payload}", Name, payload.ToJsonString());
        }
    };

    /// <summary>
    /// Eingänge: zuerst die HDMI-Eingänge mit den Namen vom TV (z. B. „HDMI 3 (SHIELD)“ mit dem CEC-Namen),
    /// dann die Startseite und die Apps. Für den TV ist ein HDMI-Eingang auch nur eine App; so zeigt die
    /// Oberfläche „Netflix“ statt einer App-Kennung, und Szenen können eine App starten.
    /// </summary>
    private async Task LoadInputsAsync(WebOsSession session, CancellationToken ct)
    {
        try
        {
            var payload = await session.RequestAsync("ssap://tv/getExternalInputList", null, _options.RequestTimeout, ct);
            var inputs = new List<DeviceInput>();
            var byApp = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var device in payload["devices"]?.AsArray() ?? [])
            {
                var id = device?["id"]?.GetValue<string>();
                if (id is null)
                {
                    continue;
                }
                var label = device!["label"]?.GetValue<string>() ?? id;
                var cecName = device["subList"]?.AsArray().Select(s => s?["osdName"]?.GetValue<string>()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                inputs.Add(new DeviceInput(id, cecName is null ? label : $"{label} ({cecName})"));
                if (device["appId"]?.GetValue<string>() is { } appId)
                {
                    byApp[appId] = id;
                }
            }
            if (inputs.Count > 0)
            {
                _inputByApp = byApp;
                _hdmiInputs = inputs;
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            Logger.LogWarning("{Name}: Eingänge nicht abrufbar: {Message}", Name, ex.Message);
        }

        try
        {
            var payload = await session.RequestAsync("ssap://com.webos.applicationManager/listLaunchPoints", null, _options.RequestTimeout, ct);
            var apps = new List<DeviceInput>();
            foreach (var launchPoint in payload["launchPoints"]?.AsArray() ?? [])
            {
                var id = launchPoint?["id"]?.GetValue<string>();
                var title = launchPoint?["title"]?.GetValue<string>()?.Trim();
                if (id is null || string.IsNullOrEmpty(title) || IsHdmiApp(id) || id == HomeApp)
                {
                    continue;
                }
                apps.Add(new DeviceInput(id, title));
            }
            _appInputs = [HomeInput, .. apps.DistinctBy(a => a.Id).OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            Logger.LogWarning("{Name}: Apps nicht abrufbar: {Message}", Name, ex.Message);
        }

        UpdateCapabilities(Capabilities with { Inputs = [.. _hdmiInputs, .. _appInputs] });
    }

    private bool IsHdmiApp(string appId) => _inputByApp.ContainsKey(appId) || HdmiApp().IsMatch(appId);

    private bool IsHdmiInput(string inputId) =>
        _hdmiInputs.Any(i => i.Id == inputId) || inputId.StartsWith("HDMI_", StringComparison.Ordinal);

    // ---------- Zustand aus den Meldungen ----------

    private void ApplyPower(JsonNode payload)
    {
        var state = payload["state"]?.GetValue<string>();
        var processing = payload["processing"]?.GetValue<string>();
        _rawPowerState = state;
        var power = MapPowerState(state, processing);
        if (power != PowerState.Unknown)
        {
            UpdateState(s => s with { Power = power });
        }
    }

    internal static PowerState MapPowerState(string? state, string? processing)
    {
        if (processing is "Request Power Off" or "Request Suspend" or "Prepare Suspend" or "Request Active Standby" or "Prepare Active Standby")
        {
            return PowerState.Off;
        }
        return state switch
        {
            "Active" or "Screen Off" or "Screen Saver" => PowerState.On,
            "Active Standby" or "Suspend" or "Power Off" => PowerState.Off,
            _ => PowerState.Unknown,
        };
    }

    /// <summary>webOS 5+ meldet <c>volumeStatus.volume/muteStatus</c>, ältere Versionen <c>volume/muted</c>.</summary>
    private void ApplyVolume(JsonNode payload)
    {
        var status = payload["volumeStatus"] ?? payload;
        var volume = Number(status["volume"]);
        var muted = status["muteStatus"]?.GetValue<bool>() ?? status["muted"]?.GetValue<bool>();
        if (Number(status["maxVolume"]) is { } max && max > 0 && Capabilities.Volume?.Max != max)
        {
            UpdateCapabilities(Capabilities with { Volume = new VolumeRange(0, max, 1) });
        }
        UpdateState(s => s with { Volume = volume ?? s.Volume, Muted = muted ?? s.Muted });
    }

    private void ApplyForegroundApp(JsonNode payload)
    {
        var appId = payload["appId"]?.GetValue<string>();
        if (string.IsNullOrEmpty(appId))
        {
            return;
        }
        UpdateState(s => s with { Input = InputForApp(appId) });
    }

    /// <summary>HDMI-Eingänge laufen als App (com.webos.app.hdmi3 → HDMI_3), andere Apps bleiben als App-Kennung stehen.</summary>
    internal string InputForApp(string appId)
    {
        if (_inputByApp.TryGetValue(appId, out var input))
        {
            return input;
        }
        var match = HdmiApp().Match(appId);
        return match.Success ? $"HDMI_{match.Groups[1].Value}" : appId;
    }

    [GeneratedRegex(@"^com\.webos\.app\.hdmi(\d+)$")]
    private static partial Regex HdmiApp();

    private static decimal? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<decimal>(out var number) ? number
        : node is JsonValue text && text.TryGetValue<string>(out var s) && decimal.TryParse(s, CultureInfo.InvariantCulture, out var parsed) ? parsed
        : null;

    // ---------- Befehle ----------

    public override async Task SetPowerAsync(bool on, CancellationToken ct)
    {
        var session = Session;
        if (!on)
        {
            if (session is null)
            {
                // Nicht erreichbar: der TV ist schon aus
                return;
            }
            await session.RequestAsync("ssap://system/turnOff", null, _options.RequestTimeout, ct);
            UpdateState(s => s with { Power = PowerState.Off });
            return;
        }

        if (session is not null && _rawPowerState == "Screen Off")
        {
            // Nur der Bildschirm ist aus, der TV läuft
            await session.RequestAsync("ssap://com.webos.service.tvpower/power/turnOnScreen", null, _options.RequestTimeout, ct);
            return;
        }
        if (session is not null && State.Power == PowerState.On)
        {
            return;
        }
        if (_mac is null)
        {
            throw new DeviceUnavailableException($"{Name}: Einschalten geht nur per Wake-on-LAN, dafür fehlt die MAC-Adresse");
        }
        await _options.WakeOnLan(_mac, ct);
        Logger.LogInformation("{Name}: Wake-on-LAN an {Mac} gesendet", Name, _mac);
        Interlocked.Exchange(ref _fastUntil, Now() + (long)(_options.WakeWindow.TotalSeconds * System.Diagnostics.Stopwatch.Frequency));
        if (session is null)
        {
            UpdateState(s => s with { Connection = ConnectionState.Connecting });
        }
        Wake();
    }

    /// <summary>HDMI-Eingang umschalten, Startseite per HOME-Taste, sonst die App starten.</summary>
    public override async Task SetInputAsync(string inputId, CancellationToken ct)
    {
        var session = RequireSession();
        if (IsHdmiInput(inputId))
        {
            await session.RequestAsync("ssap://tv/switchInput", new JsonObject { ["inputId"] = inputId }, _options.RequestTimeout, ct);
        }
        else if (inputId == HomeApp)
        {
            await session.SendButtonAsync("HOME", _options.RequestTimeout, ct);
        }
        else
        {
            await session.RequestAsync("ssap://system.launcher/launch", new JsonObject { ["id"] = inputId }, _options.RequestTimeout, ct);
        }
        UpdateState(s => s with { Input = inputId });
    }

    public override async Task SetVolumeAsync(decimal volume, CancellationToken ct)
    {
        var value = (int)Math.Round(volume);
        await RequireSession().RequestAsync("ssap://audio/setVolume", new JsonObject { ["volume"] = value }, _options.RequestTimeout, ct);
        UpdateState(s => s with { Volume = value });
    }

    public override async Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        if (commandId == StandardCommands.Power.Id)
        {
            await SetPowerAsync(State.Power != PowerState.On, ct);
            return;
        }
        var session = RequireSession();
        if (commandId == StandardCommands.Mute.Id)
        {
            var mute = State.Muted != true;
            await session.RequestAsync("ssap://audio/setMute", new JsonObject { ["mute"] = mute }, _options.RequestTimeout, ct);
            UpdateState(s => s with { Muted = mute });
            return;
        }
        var (_, button, uri) = FixedCommands[commandId];
        if (button is not null)
        {
            await session.SendButtonAsync(button, _options.RequestTimeout, ct);
        }
        else
        {
            await session.RequestAsync(uri!, null, _options.RequestTimeout, ct);
        }
    }

    private WebOsSession RequireSession() =>
        Session ?? throw new DeviceUnavailableException(State.NeedsPairing
            ? $"{Name}: noch nicht gekoppelt"
            : $"{Name}: keine Verbindung zum TV (aus oder nicht erreichbar)");

    // ---------- Koppeln ----------

    /// <summary>Verbindet sich eigens, lässt den TV nachfragen und wartet auf die Bestätigung (bis 60 s).</summary>
    public async Task<PairingResult> StartPairingAsync(CancellationToken ct)
    {
        WebOsSession session;
        try
        {
            session = await WebOsSession.ConnectAsync(OrderedEndpoints(), _options.ConnectTimeout, ct);
        }
        catch (IOException ex)
        {
            throw new DeviceUnavailableException($"{Name}: TV nicht erreichbar, zum Koppeln muss er eingeschaltet sein ({ex.Message})", ex);
        }

        await using (session)
        {
            string key;
            try
            {
                key = await session.RegisterAsync(_clientKey, _options.PairingTimeout, _options.RequestTimeout, ct);
            }
            catch (TimeoutException ex)
            {
                throw new DeviceUnavailableException($"{Name}: am TV wurde nicht rechtzeitig bestätigt", ex);
            }

            var unchanged = key == _clientKey && !_pairingRequired;
            if (key != _clientKey)
            {
                await Context.SaveSettingsAsync(new Dictionary<string, string?> { [WebOsDriver.ClientKeyKey] = key }, ct);
            }
            _clientKey = key;
            _pairingRequired = false;
            UpdateState(s => s with { NeedsPairing = false, Connection = Session is null ? ConnectionState.Connecting : s.Connection });
            Logger.LogInformation("{Name}: gekoppelt", Name);
            Wake();
            return new PairingResult(true, unchanged ? "Bereits gekoppelt" : "Gekoppelt");
        }
    }

    public Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct) =>
        throw new NotSupportedException($"{Name}: LG-Fernseher werden am TV bestätigt, ohne Code");

    public override async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        if (_loop is not null)
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        await base.DisposeAsync();
    }
}
