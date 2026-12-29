using System.Security.Cryptography.X509Certificates;
using Remote;

namespace RemoteHub.Probe.AndroidTv;

/// <summary>
/// Steuerverbindung auf Port 6466. Das Gerät schickt zuerst remote_configure und remote_set_active, beides
/// muss beantwortet werden. Danach meldet es mit remote_start den Einschaltzustand und schickt regelmäßig
/// Pings, die ebenfalls beantwortet werden müssen. Ablauf wie in androidtvremote2 (remote.py).
/// </summary>
internal sealed class AtvRemoteSession : IAsyncDisposable
{
    public const int Port = 6466;

    // Ping, Tasten, Ein/Aus, Lautstärke, App-Links
    private const int WantedFeatures = 1 | 2 | 32 | 64 | 512;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

    private readonly ProtoConnection _connection;
    private readonly Action<string> _report;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _handler;
    private int _activeFeatures = WantedFeatures;

    private AtvRemoteSession(ProtoConnection connection, Action<string> report)
    {
        _connection = connection;
        _report = report;
        _handler = Task.Run(HandleMessagesAsync);
    }

    public string? Device { get; private set; }

    public bool? IsOn { get; private set; }

    public static async Task<AtvRemoteSession> ConnectAsync(
        string host, X509Certificate2 clientCertificate, Action<string> report, CancellationToken ct)
    {
        var connection = await ProtoConnection.ConnectAsync(host, Port, clientCertificate, StartTimeout, ct);
        var session = new AtvRemoteSession(connection, report);
        try
        {
            await session._started.Task.WaitAsync(StartTimeout, ct);
            return session;
        }
        catch (TimeoutException)
        {
            await session.DisposeAsync();
            throw new TimeoutException("Keine Startmeldung vom Gerät. Ist es gekoppelt (shield pair)?");
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    public Task SendKeyAsync(RemoteKeyCode key, CancellationToken ct) =>
        _connection.SendAsync(new RemoteMessage
        {
            RemoteKeyInject = new RemoteKeyInject { KeyCode = key, Direction = RemoteDirection.Short },
        }, ct);

    public Task LaunchAsync(string appLink, CancellationToken ct) =>
        _connection.SendAsync(new RemoteMessage
        {
            RemoteAppLinkLaunchRequest = new RemoteAppLinkLaunchRequest { AppLink = appLink },
        }, ct);

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _connection.DisposeAsync();
        await _handler;
        _cts.Dispose();
    }

    private async Task HandleMessagesAsync()
    {
        try
        {
            await foreach (var raw in _connection.ReadAllAsync(_cts.Token))
            {
                await HandleAsync(RemoteMessage.Parser.ParseFrom(raw), _cts.Token);
            }

            _started.TrySetException(new IOException("Das Gerät hat die Verbindung beendet. Ist es gekoppelt (shield pair)?"));
        }
        catch (OperationCanceledException)
        {
            _started.TrySetCanceled();
        }
        catch (Exception ex)
        {
            _started.TrySetException(ex);
        }
    }

    private async Task HandleAsync(RemoteMessage message, CancellationToken ct)
    {
        if (message.RemoteConfigure is { } configure)
        {
            var info = configure.DeviceInfo;
            Device = info is null ? null : $"{info.Vendor} {info.Model}, Version {info.AppVersion}";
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
            _report($"Eingeschaltet: {(start.Started ? "ja" : "nein")}");
            _started.TrySetResult();
        }
        else if (message.RemoteImeKeyInject is { AppInfo: { } app })
        {
            _report($"Aktive App: {app.AppPackage}");
        }
        else if (message.RemoteSetVolumeLevel is { } volume)
        {
            _report($"Lautstärke: {volume.VolumeLevel}/{volume.VolumeMax}{(volume.VolumeMuted ? " (stumm)" : "")}");
        }
        else if (message.RemoteError is not null)
        {
            _report("Das Gerät meldet einen Fehler (remote_error)");
        }
    }
}
