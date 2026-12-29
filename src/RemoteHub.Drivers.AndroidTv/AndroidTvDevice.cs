using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Remote;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>Zeitwerte und Ports; Tests ersetzen sie.</summary>
internal sealed record AndroidTvOptions
{
    public static AndroidTvOptions Default { get; } = new();

    public int RemotePort { get; init; } = 6466;

    public int PairingPort { get; init; } = 6467;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Bis remote_start kommt.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Das Gerät pingt etwa alle 5 s; bleibt das so lange aus, ist die Verbindung tot.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>So lange bleibt eine angefangene Kopplung offen, dann verschwindet der Code am Fernseher.</summary>
    public TimeSpan PairingWindow { get; init; } = TimeSpan.FromMinutes(2);

    public IReadOnlyList<TimeSpan> Backoff { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    public TimeSpan BackoffFor(int attempt) => Backoff[Math.Min(attempt, Backoff.Count - 1)];
}

/// <summary>
/// Ein Android-TV-Gerät: hält die Steuerverbindung, meldet Einschaltzustand und App im Vordergrund,
/// schickt Tasten und startet Apps. Ohne Zertifikat oder wenn das Gerät es ablehnt, verbindet es sich
/// nicht von selbst, sondern verlangt ein Koppeln (Code vom Bildschirm).
/// </summary>
internal sealed class AndroidTvDevice : DeviceBase, IPairableDevice
{
    /// <summary>Eingang „Startseite“; gewählt wird sie mit der HOME-Taste.</summary>
    internal const string HomeInput = "home";

    /// <summary>Launcher von Android TV und Google TV: im Vordergrund heißt das „Startseite“.</summary>
    private static readonly HashSet<string> LauncherPackages =
    [
        "com.google.android.tvlauncher",
        "com.google.android.leanbacklauncher",
        "com.google.android.apps.tv.launcherx",
    ];

    private static readonly Dictionary<string, (DeviceCommand Command, RemoteKeyCode Key)> FixedCommands =
        new (DeviceCommand Command, RemoteKeyCode Key)[]
        {
            (StandardCommands.Up, RemoteKeyCode.KeycodeDpadUp),
            (StandardCommands.Down, RemoteKeyCode.KeycodeDpadDown),
            (StandardCommands.Left, RemoteKeyCode.KeycodeDpadLeft),
            (StandardCommands.Right, RemoteKeyCode.KeycodeDpadRight),
            (StandardCommands.Ok, RemoteKeyCode.KeycodeDpadCenter),
            (StandardCommands.Back, RemoteKeyCode.KeycodeBack),
            (StandardCommands.Home, RemoteKeyCode.KeycodeHome),
            (StandardCommands.Menu, RemoteKeyCode.KeycodeMenu),
            (StandardCommands.Info, RemoteKeyCode.KeycodeInfo),
            (new DeviceCommand("Settings", "Einstellungen"), RemoteKeyCode.KeycodeSettings),
            (StandardCommands.VolumeUp, RemoteKeyCode.KeycodeVolumeUp),
            (StandardCommands.VolumeDown, RemoteKeyCode.KeycodeVolumeDown),
            (StandardCommands.Mute, RemoteKeyCode.KeycodeVolumeMute),
            (StandardCommands.PlayPause, RemoteKeyCode.KeycodeMediaPlayPause),
            (StandardCommands.Play, RemoteKeyCode.KeycodeMediaPlay),
            (StandardCommands.Pause, RemoteKeyCode.KeycodeMediaPause),
            (StandardCommands.Stop, RemoteKeyCode.KeycodeMediaStop),
            (StandardCommands.Previous, RemoteKeyCode.KeycodeMediaPrevious),
            (StandardCommands.Next, RemoteKeyCode.KeycodeMediaNext),
            (StandardCommands.Rewind, RemoteKeyCode.KeycodeMediaRewind),
            (StandardCommands.FastForward, RemoteKeyCode.KeycodeMediaFastForward),
            (StandardCommands.ChannelUp, RemoteKeyCode.KeycodeChannelUp),
            (StandardCommands.ChannelDown, RemoteKeyCode.KeycodeChannelDown),
            (StandardCommands.Red, RemoteKeyCode.KeycodeProgRed),
            (StandardCommands.Green, RemoteKeyCode.KeycodeProgGreen),
            (StandardCommands.Yellow, RemoteKeyCode.KeycodeProgYellow),
            (StandardCommands.Blue, RemoteKeyCode.KeycodeProgBlue),
            (StandardCommands.Guide, RemoteKeyCode.KeycodeGuide),
        }
        .Concat(StandardCommands.Digits.Select((command, digit) => (Command: command, Key: (RemoteKeyCode)((int)RemoteKeyCode.Keycode0 + digit))))
        .ToDictionary(c => c.Command.Id);

    /// <summary>
    /// Start per https-Link wie in der Home-Assistant-Integration „Android TV Remote“.
    /// <c>market://launch?id=</c> setzt die Shield nicht zuverlässig um; es bleibt der Rückfall für andere Apps.
    /// </summary>
    private static readonly Dictionary<string, string> KnownAppLinks = new()
    {
        ["com.google.android.youtube.tv"] = "https://www.youtube.com",
        ["com.netflix.ninja"] = "https://www.netflix.com/title",
        ["com.amazon.amazonvideo.livingroom"] = "https://app.primevideo.com",
        ["com.disney.disneyplus"] = "https://www.disneyplus.com",
    };

    private readonly AndroidTvOptions _options;
    private readonly string _host;
    private readonly Dictionary<string, (DeviceCommand Command, RemoteKeyCode Key)> _extraCommands;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _gate = new();
    private volatile X509Certificate2? _certificate;
    private volatile bool _pairingRequired;
    private AtvRemoteSession? _session;
    private AtvPairingSession? _pairing;
    private Task? _loop;

    public AndroidTvDevice(DeviceContext context, AndroidTvOptions options)
        : this(context, options, ParseKeys(context.Get(AndroidTvDriver.KeysKey) ?? "", out var invalid), invalid)
    {
    }

    private AndroidTvDevice(
        DeviceContext context, AndroidTvOptions options,
        Dictionary<string, (DeviceCommand Command, RemoteKeyCode Key)> extraCommands, IReadOnlyList<string> invalidKeys)
        : base(context, BuildCapabilities(context, extraCommands))
    {
        _options = options;
        _extraCommands = extraCommands;
        if (invalidKeys.Count > 0)
        {
            Logger.LogWarning("{Name}: unbekannte Zusatztasten ignoriert: {Keys}", Name, string.Join(", ", invalidKeys));
        }
        _host = context.Get(AndroidTvDriver.HostKey) ?? "";
        _certificate = AtvCertificate.TryLoad(context.Get(AndroidTvDriver.CertificateKey));
        if (_certificate is null && context.Get(AndroidTvDriver.CertificateKey) is not null)
        {
            Logger.LogWarning("{Name}: gespeichertes Zertifikat ist unbrauchbar, bitte neu koppeln", Name);
        }
    }

    private static DeviceCapabilities BuildCapabilities(
        DeviceContext context, Dictionary<string, (DeviceCommand Command, RemoteKeyCode Key)> extraCommands) => new(
        PowerControl.Discrete,
        [new DeviceInput(HomeInput, "Startseite"), .. ParseApps(context.Get(AndroidTvDriver.AppsKey) ?? AndroidTvDriver.DefaultApps)],
        Volume: null,
        [StandardCommands.Power, .. FixedCommands.Values.Select(c => c.Command), .. extraCommands.Values.Select(c => c.Command)],
        ReportsState: true,
        PairingKind.CodeFromScreen);

    /// <summary>
    /// Zusatztasten aus der Einstellung, z. B. „KEYCODE_E=EPG, c=Kontextmenü“. Das Präfix KEYCODE_ ist optional,
    /// die Kennung des Befehls ist der volle Tastencode. Unbekannte Codes landen in <paramref name="invalid"/>.
    /// </summary>
    internal static Dictionary<string, (DeviceCommand Command, RemoteKeyCode Key)> ParseKeys(string text, out IReadOnlyList<string> invalid)
    {
        var keys = new Dictionary<string, (DeviceCommand, RemoteKeyCode)>(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (var entry in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2, StringSplitOptions.TrimEntries);
            var name = parts[0].ToUpperInvariant();
            if (!name.StartsWith("KEYCODE_", StringComparison.Ordinal))
            {
                name = "KEYCODE_" + name;
            }
            // Die erzeugten C#-Namen haben keine Unterstriche: KEYCODE_MEDIA_PLAY → KeycodeMediaPlay
            if (!Enum.TryParse<RemoteKeyCode>(name.Replace("_", ""), ignoreCase: true, out var key) || !Enum.IsDefined(key) || key == RemoteKeyCode.KeycodeUnknown)
            {
                unknown.Add(parts[0]);
                continue;
            }
            var label = parts.Length == 2 && parts[1].Length > 0 ? parts[1] : name["KEYCODE_".Length..];
            keys.TryAdd(name, (new DeviceCommand(name, label), key));
        }
        invalid = unknown;
        return keys;
    }

    /// <summary>„com.netflix.ninja=Netflix, org.xbmc.kodi“: Paketname, optional mit Anzeigename.</summary>
    internal static List<DeviceInput> ParseApps(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(entry =>
            {
                var parts = entry.Split('=', 2, StringSplitOptions.TrimEntries);
                return new DeviceInput(parts[0], parts.Length == 2 && parts[1].Length > 0 ? parts[1] : parts[0]);
            })
            .Where(a => a.Id.Length > 0 && a.Id != HomeInput)
            .DistinctBy(a => a.Id)
            .ToList();

    private AtvRemoteSession? Session
    {
        get { lock (_gate) return _session; }
        set { lock (_gate) _session = value; }
    }

    public override Task StartAsync(CancellationToken ct)
    {
        UpdateState(s => s with
        {
            Connection = _certificate is null ? ConnectionState.Disconnected : ConnectionState.Connecting,
            NeedsPairing = _certificate is null,
        });
        _loop ??= Task.Run(() => RunAsync(_disposed.Token));
        return Task.CompletedTask;
    }

    // ---------- Verbindung ----------

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        var suspicious = 0;
        while (!ct.IsCancellationRequested)
        {
            var certificate = _certificate;
            if (certificate is null || _pairingRequired)
            {
                UpdateState(s => s with { Connection = ConnectionState.Disconnected, NeedsPairing = true });
                if (!await WaitForWakeAsync(Timeout.InfiniteTimeSpan, ct))
                {
                    break;
                }
                continue;
            }

            AtvRemoteSession? session = null;
            var connected = false;
            try
            {
                session = await AtvRemoteSession.ConnectAsync(_host, _options.RemotePort, certificate,
                    _options.ConnectTimeout, _options.StartTimeout, _options.IdleTimeout, Subscribe, ct);
                Session = session;
                connected = true;
                attempt = 0;
                suspicious = 0;
                Logger.LogInformation("{Name}: verbunden ({Info})", Name, session.DeviceInfo ?? "ohne Geräteinfo");
                UpdateState(s => s with
                {
                    Connection = ConnectionState.Connected,
                    NeedsPairing = false,
                    Power = session.IsOn ? PowerState.On : PowerState.Off,
                });

                // Mit Abbruch, sonst hängt das Beenden des Geräts, solange die Verbindung steht
                var reason = await session.Closed.WaitAsync(ct);
                Logger.LogInformation("{Name}: Verbindung beendet ({Reason})", Name, reason?.Message ?? "ohne Grund");
            }
            catch (AtvPairingRequiredException ex)
            {
                // Eine Verbindung, die ohne jede Meldung endet, kann auch ein Neustart des Geräts sein: erst beim zweiten Mal
                if (ex.Definite || ++suspicious >= 2)
                {
                    Logger.LogWarning("{Name}: das Gerät lehnt das Zertifikat ab, bitte neu koppeln", Name);
                    _pairingRequired = true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var level = connected || attempt == 0 ? LogLevel.Warning : LogLevel.Debug;
                Logger.Log(level, "{Name}: keine Verbindung: {Message}", Name, ex.Message);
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
                    // Im Standby bleibt das Gerät im Netz; nicht erreichbar heißt also eher: Strom weg
                    Power = s.NeedsPairing || _pairingRequired ? s.Power : PowerState.Off,
                    NeedsPairing = s.NeedsPairing || _pairingRequired,
                });
            }

            if (!await WaitForWakeAsync(_options.BackoffFor(attempt++), ct))
            {
                break;
            }
        }
    }

    private void Subscribe(AtvRemoteSession session)
    {
        session.StartChanged += on => UpdateState(s => s with { Power = on ? PowerState.On : PowerState.Off });
        session.AppChanged += package => UpdateState(s => s with { Input = InputForApp(package) });
        session.ErrorReported += rejected => Logger.LogWarning("{Name}: das Gerät meldet einen Fehler zu {Message}", Name, rejected);
        session.Received += message => Logger.LogDebug("{Name} < {Message}", Name, message);
    }

    internal static string InputForApp(string package) => LauncherPackages.Contains(package) ? HomeInput : package;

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

    // ---------- Befehle ----------

    /// <summary>Diskret: WAKEUP und SLEEP statt der Umschalttaste POWER.</summary>
    public override async Task SetPowerAsync(bool on, CancellationToken ct)
    {
        var session = Session;
        if (session is null && !on)
        {
            // Nicht erreichbar: das Gerät ist schon aus
            return;
        }
        await RequireSession().SendKeyAsync(on ? RemoteKeyCode.KeycodeWakeup : RemoteKeyCode.KeycodeSleep, ct);
        UpdateState(s => s with { Power = on ? PowerState.On : PowerState.Off });
    }

    /// <summary>Startseite per HOME-Taste, Apps über market://launch?id=&lt;paket&gt; (wie androidtvremote2).</summary>
    public override async Task SetInputAsync(string inputId, CancellationToken ct)
    {
        var session = RequireSession();
        if (inputId == HomeInput)
        {
            await session.SendKeyAsync(RemoteKeyCode.KeycodeHome, ct);
        }
        else
        {
            var link = KnownAppLinks.TryGetValue(inputId, out var known) ? known
                : Uri.TryCreate(inputId, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? inputId
                : "market://launch?id=" + inputId;
            Logger.LogDebug("{Name} > App-Link {Link}", Name, link);
            await session.LaunchAsync(link, ct);
        }
        UpdateState(s => s with { Input = inputId });
    }

    public override Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        if (commandId == StandardCommands.Power.Id)
        {
            return SetPowerAsync(State.Power != PowerState.On, ct);
        }
        var key = FixedCommands.TryGetValue(commandId, out var fixedCommand) ? fixedCommand.Key : _extraCommands[commandId].Key;
        Logger.LogDebug("{Name} > Taste {Key}", Name, key);
        return RequireSession().SendKeyAsync(key, ct);
    }

    private AtvRemoteSession RequireSession() =>
        Session ?? throw new DeviceUnavailableException(State.NeedsPairing
            ? $"{Name}: noch nicht gekoppelt"
            : $"{Name}: keine Verbindung zum Gerät");

    // ---------- Koppeln ----------

    /// <summary>
    /// Baut die Pairing-Verbindung auf; danach zeigt das Gerät einen Code am Fernseher. Fehlt das Zertifikat,
    /// wird eines erzeugt und gespeichert. Die Verbindung bleibt bis zum Code offen, höchstens <see cref="AndroidTvOptions.PairingWindow"/>.
    /// </summary>
    public async Task<PairingResult> StartPairingAsync(CancellationToken ct)
    {
        await ClosePairingAsync();
        var certificate = _certificate;
        if (certificate is null)
        {
            var (created, base64) = AtvCertificate.Create();
            await Context.SaveSettingsAsync(new Dictionary<string, string?> { [AndroidTvDriver.CertificateKey] = base64 }, ct);
            _certificate = certificate = created;
            Logger.LogInformation("{Name}: neues Client-Zertifikat erzeugt", Name);
        }

        AtvPairingSession pairing;
        try
        {
            pairing = await AtvPairingSession.StartAsync(_host, _options.PairingPort, certificate, "RemoteHub", _options.ConnectTimeout, ct);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
        {
            throw new DeviceUnavailableException($"{Name}: Koppeln nicht möglich, ist das Gerät eingeschaltet? ({ex.Message})", ex);
        }

        lock (_gate)
        {
            _pairing = pairing;
        }
        _ = ClosePairingLaterAsync(pairing);
        return new PairingResult(false, "Den Code eingeben, den das Gerät jetzt am Fernseher zeigt (6 Zeichen).");
    }

    public async Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct)
    {
        AtvPairingSession? pairing;
        lock (_gate)
        {
            pairing = _pairing;
        }
        if (pairing is null)
        {
            throw new ValidationException("Pairing", "Kein Koppeln aktiv oder abgelaufen, bitte neu starten");
        }

        try
        {
            // Bei einem Tippfehler (Prüfsumme) bleibt die Verbindung offen, der Code kann erneut eingegeben werden
            await pairing.CompleteAsync(code, ct);
        }
        catch (IOException ex)
        {
            await ClosePairingAsync();
            throw new DeviceUnavailableException($"{Name}: Koppeln abgelehnt ({ex.Message})", ex);
        }

        await ClosePairingAsync();
        _pairingRequired = false;
        UpdateState(s => s with { NeedsPairing = false, Connection = Session is null ? ConnectionState.Connecting : s.Connection });
        Logger.LogInformation("{Name}: gekoppelt", Name);
        Wake();
        return new PairingResult(true, "Gekoppelt");
    }

    private async Task ClosePairingLaterAsync(AtvPairingSession pairing)
    {
        try
        {
            await Task.Delay(_options.PairingWindow, _disposed.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        bool current;
        lock (_gate)
        {
            current = ReferenceEquals(_pairing, pairing);
        }
        if (current)
        {
            await ClosePairingAsync();
        }
    }

    private async Task ClosePairingAsync()
    {
        AtvPairingSession? pairing;
        lock (_gate)
        {
            pairing = _pairing;
            _pairing = null;
        }
        if (pairing is not null)
        {
            await pairing.DisposeAsync();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        await ClosePairingAsync();
        if (_loop is not null)
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        await base.DisposeAsync();
    }
}
