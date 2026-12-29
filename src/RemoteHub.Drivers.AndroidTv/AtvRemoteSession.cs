using System.Diagnostics;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Remote;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>
/// Das Gerät lehnt das Client-Zertifikat ab, es muss (neu) gekoppelt werden.
/// <paramref name="definite"/> ist false, wenn das nur vermutet wird (Verbindung ohne jede Meldung beendet).
/// </summary>
internal sealed class AtvPairingRequiredException(bool definite, Exception? inner = null)
    : Exception("Das Gerät kennt das Zertifikat nicht, bitte neu koppeln", inner)
{
    public bool Definite { get; } = definite;
}

/// <summary>
/// Steuerverbindung auf Port 6466, Ablauf wie in androidtvremote2 (remote.py): Das Gerät schickt
/// remote_configure und remote_set_active, beides wird beantwortet. Danach meldet es mit remote_start
/// den Einschaltzustand, mit remote_ime_key_inject die App im Vordergrund und schickt etwa alle 5 s
/// einen Ping, der beantwortet werden muss. Kommt länger nichts, gilt die Verbindung als tot.
/// </summary>
internal sealed class AtvRemoteSession : IAsyncDisposable
{
    // Ping, Tasten, IME, Ein/Aus, Lautstärke, App-Links (wie androidtvremote2). Ohne IME meldet das Gerät
    // die App im Vordergrund nicht (remote_ime_key_inject.app_info).
    private const int WantedFeatures = 1 | 2 | 4 | 32 | 64 | 512;

    private readonly ProtoConnection _connection;
    private readonly TimeSpan _idleTimeout;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _handler;
    private readonly Task _watchdog;
    private int _activeFeatures = WantedFeatures;
    private long _lastMessage = Stopwatch.GetTimestamp();
    private bool _anyMessage;

    private AtvRemoteSession(ProtoConnection connection, TimeSpan idleTimeout)
    {
        _connection = connection;
        _idleTimeout = idleTimeout;
        _handler = Task.Run(HandleMessagesAsync);
        _watchdog = Task.Run(WatchdogAsync);
    }

    /// <summary>Einschaltzustand (remote_start.started), erste Meldung kommt vor dem Ende von <see cref="ConnectAsync"/>.</summary>
    public event Action<bool>? StartChanged;

    /// <summary>Paketname der App im Vordergrund.</summary>
    public event Action<string>? AppChanged;

    /// <summary>Das Gerät beanstandet eine Nachricht (remote_error); Inhalt ist die beanstandete Nachricht.</summary>
    public event Action<string>? ErrorReported;

    /// <summary>Jede Meldung des Geräts außer Pings, für das Debug-Log.</summary>
    public event Action<RemoteMessage>? Received;

    public bool IsOn { get; private set; }

    /// <summary>Hersteller, Modell und Version aus remote_configure.</summary>
    public string? DeviceInfo { get; private set; }

    /// <summary>Endet, wenn die Verbindung weg ist; liefert den Grund (null beim eigenen Schließen).</summary>
    public Task<Exception?> Closed => _closed.Task;

    public static async Task<AtvRemoteSession> ConnectAsync(
        string host, int port, X509Certificate2 clientCertificate, TimeSpan connectTimeout, TimeSpan startTimeout,
        TimeSpan idleTimeout, Action<AtvRemoteSession>? subscribe, CancellationToken ct)
    {
        ProtoConnection connection;
        try
        {
            connection = await ProtoConnection.ConnectAsync(host, port, clientCertificate, connectTimeout, ct);
        }
        catch (AuthenticationException ex)
        {
            // TLS 1.2: das Gerät lehnt das Zertifikat schon beim Verbindungsaufbau ab
            throw new AtvPairingRequiredException(definite: true, ex);
        }

        var session = new AtvRemoteSession(connection, idleTimeout);
        subscribe?.Invoke(session);
        try
        {
            await session._started.Task.WaitAsync(startTimeout, ct);
            return session;
        }
        catch (Exception ex)
        {
            await session.DisposeAsync();
            if (ct.IsCancellationRequested)
            {
                throw;
            }
            if (ex is AuthenticationException || ex.InnerException is AuthenticationException)
            {
                // TLS 1.3: die Ablehnung kommt erst nach dem Verbindungsaufbau
                throw new AtvPairingRequiredException(definite: true, ex);
            }
            if (!session._anyMessage && ex is IOException)
            {
                throw new AtvPairingRequiredException(definite: false, ex);
            }
            if (ex is TimeoutException)
            {
                throw new TimeoutException($"Keine Startmeldung innerhalb von {startTimeout.TotalSeconds:F0} s", ex);
            }
            throw;
        }
    }

    public Task SendKeyAsync(RemoteKeyCode key, CancellationToken ct) =>
        _connection.SendAsync(new RemoteMessage
        {
            RemoteKeyInject = new RemoteKeyInject { KeyCode = key, Direction = RemoteDirection.Short },
        }, ct);

    /// <summary>App per Link starten: URL (z. B. https://www.youtube.com) oder market://launch?id=&lt;paket&gt;.</summary>
    public Task LaunchAsync(string appLink, CancellationToken ct) =>
        _connection.SendAsync(new RemoteMessage
        {
            RemoteAppLinkLaunchRequest = new RemoteAppLinkLaunchRequest { AppLink = appLink },
        }, ct);

    private async Task HandleMessagesAsync()
    {
        Exception? reason = null;
        try
        {
            await foreach (var raw in _connection.ReadAllAsync(_cts.Token))
            {
                _anyMessage = true;
                Interlocked.Exchange(ref _lastMessage, Stopwatch.GetTimestamp());
                await HandleAsync(RemoteMessage.Parser.ParseFrom(raw), _cts.Token);
            }
            reason = new IOException("Das Gerät hat die Verbindung beendet");
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            reason = ex;
        }
        finally
        {
            _started.TrySetException(reason ?? new IOException("Verbindung beendet"));
            _closed.TrySetResult(reason);
        }
    }

    private async Task HandleAsync(RemoteMessage message, CancellationToken ct)
    {
        if (message.RemotePingRequest is null)
        {
            Received?.Invoke(message);
        }

        if (message.RemoteConfigure is { } configure)
        {
            var info = configure.DeviceInfo;
            DeviceInfo = info is null ? null : $"{info.Vendor} {info.Model}, Version {info.AppVersion}";
            _activeFeatures &= configure.Code1;
            await _connection.SendAsync(new RemoteMessage
            {
                RemoteConfigure = new RemoteConfigure
                {
                    Code1 = _activeFeatures,
                    DeviceInfo = new RemoteDeviceInfo { Unknown1 = 1, Unknown2 = "1", PackageName = "atvremote", AppVersion = "1.0.0" },
                },
            }, ct);
        }
        else if (message.RemoteSetActive is not null)
        {
            await _connection.SendAsync(new RemoteMessage { RemoteSetActive = new RemoteSetActive { Active = _activeFeatures } }, ct);
        }
        else if (message.RemotePingRequest is { } ping)
        {
            await _connection.SendAsync(new RemoteMessage { RemotePingResponse = new RemotePingResponse { Val1 = ping.Val1 } }, ct);
        }
        else if (message.RemoteStart is { } start)
        {
            IsOn = start.Started;
            StartChanged?.Invoke(start.Started);
            _started.TrySetResult();
        }
        else if (message.RemoteImeKeyInject is { AppInfo.AppPackage: { Length: > 0 } package })
        {
            AppChanged?.Invoke(package);
        }
        else if (message.RemoteError is { } error)
        {
            ErrorReported?.Invoke(error.Message?.ToString() ?? error.ToString());
        }
    }

    private async Task WatchdogAsync()
    {
        var interval = _idleTimeout / 3;
        try
        {
            while (true)
            {
                await Task.Delay(interval, _cts.Token);
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastMessage)) > _idleTimeout)
                {
                    // Pings bleiben aus: Verbindung schließen, die Leseschleife meldet das Ende
                    _closed.TrySetResult(new TimeoutException($"seit {_idleTimeout.TotalSeconds:F0} s keine Meldung"));
                    await _cts.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _connection.DisposeAsync();
        await _handler;
        await _watchdog;
    }
}
