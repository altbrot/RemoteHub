using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Google.Protobuf;
using Polo.Wire.Protobuf;
using Remote;

namespace RemoteHub.Drivers.Tests.AndroidTv;

/// <summary>
/// Nachgebildetes Android-TV-Gerät mit TLS und Client-Zertifikat: Pairing (polo) mit echter Prüfsumme
/// und Steuerverbindung mit remote_configure, remote_set_active, remote_start, App-Meldungen und Pings.
/// Unbekannte Client-Zertifikate lehnt die Steuerverbindung ab wie die echte Shield.
/// </summary>
public sealed class FakeShield : IAsyncDisposable
{
    public const string Launcher = "com.google.android.tvlauncher";

    private readonly TcpListener _pairingListener;
    private readonly TcpListener _remoteListener;
    private readonly X509Certificate2 _serverCertificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Stream, SemaphoreSlim> _remotes = new();
    private readonly ConcurrentDictionary<Stream, int> _features = new();
    private readonly ConcurrentDictionary<string, bool> _paired = new();
    private readonly List<Task> _loops = [];
    private byte[]? _expectedSecret;

    /// <param name="pairingPort">0 = freier Port (Tests); 6467/6466 zum Ausprobieren mit dem echten Hub.</param>
    public FakeShield(int pairingPort = 0, int remotePort = 0)
    {
        _pairingListener = new TcpListener(IPAddress.Loopback, pairingPort);
        _remoteListener = new TcpListener(IPAddress.Loopback, remotePort);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fake-shield", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        _serverCertificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), null);

        _pairingListener.Start();
        _remoteListener.Start();
        _loops.Add(AcceptAsync(_pairingListener, HandlePairingAsync));
        _loops.Add(AcceptAsync(_remoteListener, HandleRemoteAsync));
    }

    public int PairingPort => ((IPEndPoint)_pairingListener.LocalEndpoint).Port;

    public int RemotePort => ((IPEndPoint)_remoteListener.LocalEndpoint).Port;

    /// <summary>Der Code, den das Gerät „am Fernseher“ zeigt, sobald das Pairing so weit ist.</summary>
    public string? CurrentCode { get; private set; }

    public bool IsOn { get; private set; } = true;

    public string CurrentApp { get; private set; } = Launcher;

    /// <summary>Abstand der Pings; <see cref="Timeout.InfiniteTimeSpan"/> = keine Pings (tote Verbindung).</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromMilliseconds(100);

    public int RemoteConnections;

    public int PingResponses;

    public Channel<RemoteKeyCode> Keys { get; } = Channel.CreateUnbounded<RemoteKeyCode>();

    public Channel<string> Links { get; } = Channel.CreateUnbounded<string>();

    /// <summary>Wie ein bereits gekoppeltes Gerät: dieses Zertifikat wird akzeptiert.</summary>
    public void Trust(X509Certificate2 certificate) => _paired[certificate.Thumbprint] = true;

    public bool IsPaired(X509Certificate2 certificate) => _paired.ContainsKey(certificate.Thumbprint);

    public void DropAll()
    {
        foreach (var stream in _remotes.Keys)
        {
            stream.Dispose();
        }
    }

    public async Task<RemoteKeyCode> NextKeyAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await Keys.Reader.ReadAsync(timeout.Token);
    }

    public async Task<string> NextLinkAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await Links.Reader.ReadAsync(timeout.Token);
    }

    private async Task AcceptAsync(TcpListener listener, Func<SslStream, Task> handler)
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        await using var ssl = new SslStream(client.GetStream(), false);
                        try
                        {
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                            {
                                ServerCertificate = _serverCertificate,
                                ClientCertificateRequired = true,
                                // Pairing nimmt jedes Zertifikat an, die Steuerung nur gekoppelte
                                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                                    certificate is not null && (listener == _pairingListener || _paired.ContainsKey(certificate.GetCertHashString())),
                            }, _stop.Token);
                            await handler(ssl);
                        }
                        catch (Exception)
                        {
                            // Abgelehnt oder Verbindung weg
                        }
                    }
                });
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
        }
    }

    private async Task HandlePairingAsync(SslStream ssl)
    {
        using var client = X509CertificateLoader.LoadCertificate(ssl.RemoteCertificate!.GetRawCertData());
        while (await ReadAsync(ssl) is { } raw)
        {
            var message = OuterMessage.Parser.ParseFrom(raw);
            var answer = new OuterMessage { ProtocolVersion = 2, Status = OuterMessage.Types.Status.Ok };
            if (message.PairingRequest is not null)
            {
                answer.PairingRequestAck = new PairingRequestAck { ServerName = "fake-shield" };
            }
            else if (message.Options is not null)
            {
                answer.Options = new Options { PreferredRole = Options.Types.RoleType.Input };
                answer.Options.InputEncodings.Add(new Options.Types.Encoding { Type = Options.Types.Encoding.Types.EncodingType.Hexadecimal, SymbolLength = 6 });
            }
            else if (message.Configuration is not null)
            {
                answer.ConfigurationAck = new ConfigurationAck();
                ShowCode(client);
            }
            else if (message.Secret is not null)
            {
                if (_expectedSecret is not null && message.Secret.Secret_.Span.SequenceEqual(_expectedSecret))
                {
                    answer.SecretAck = new SecretAck { Secret = message.Secret.Secret_ };
                    _paired[client.Thumbprint] = true;
                }
                else
                {
                    answer.Status = OuterMessage.Types.Status.BadSecret;
                }
            }
            await WriteAsync(ssl, answer);
        }
    }

    /// <summary>Wie das Gerät: zufällige 2 Bytes, Hash über beide Schlüssel, erstes Hash-Byte als Prüfsumme vorne.</summary>
    private void ShowCode(X509Certificate2 client)
    {
        var nonce = RandomNumberGenerator.GetBytes(2);
        using var clientKey = client.GetRSAPublicKey()!;
        using var serverKey = _serverCertificate.GetRSAPublicKey()!;
        var c = clientKey.ExportParameters(false);
        var s = serverKey.ExportParameters(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in new[] { c.Modulus!, c.Exponent!, s.Modulus!, s.Exponent! })
        {
            hash.AppendData(part.AsSpan().TrimStart((byte)0));
        }
        hash.AppendData(nonce);
        _expectedSecret = hash.GetHashAndReset();
        CurrentCode = _expectedSecret[0].ToString("X2") + Convert.ToHexString(nonce);
    }

    private async Task HandleRemoteAsync(SslStream ssl)
    {
        Interlocked.Increment(ref RemoteConnections);
        var sendLock = new SemaphoreSlim(1, 1);
        _remotes[ssl] = sendLock;
        using var pings = new CancellationTokenSource();
        try
        {
            await SendAsync(ssl, new RemoteMessage
            {
                RemoteConfigure = new RemoteConfigure
                {
                    Code1 = 622,
                    DeviceInfo = new RemoteDeviceInfo { Vendor = "NVIDIA", Model = "SHIELD Android TV", AppVersion = "5.1" },
                },
            });
            while (await ReadAsync(ssl) is { } raw)
            {
                var message = RemoteMessage.Parser.ParseFrom(raw);
                if (message.RemoteConfigure is { } configure)
                {
                    _features[ssl] = configure.Code1;
                    await SendAsync(ssl, new RemoteMessage { RemoteSetActive = new RemoteSetActive() });
                }
                else if (message.RemoteSetActive is not null)
                {
                    await SendAsync(ssl, new RemoteMessage { RemoteStart = new RemoteStart { Started = IsOn } });
                    await SendAppAsync(ssl);
                    _ = PingAsync(ssl, pings.Token);
                }
                else if (message.RemotePingResponse is not null)
                {
                    Interlocked.Increment(ref PingResponses);
                }
                else if (message.RemoteKeyInject is { } key)
                {
                    Keys.Writer.TryWrite(key.KeyCode);
                    await ApplyKeyAsync(key.KeyCode);
                }
                else if (message.RemoteAppLinkLaunchRequest is { } launch)
                {
                    Links.Writer.TryWrite(launch.AppLink);
                    const string prefix = "market://launch?id=";
                    if (launch.AppLink.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        CurrentApp = launch.AppLink[prefix.Length..];
                        await BroadcastAsync(SendAppAsync);
                    }
                }
            }
        }
        finally
        {
            await pings.CancelAsync();
            _remotes.TryRemove(ssl, out _);
            _features.TryRemove(ssl, out _);
        }

        async Task SendAsync(Stream stream, RemoteMessage message)
        {
            await sendLock.WaitAsync();
            try
            {
                await WriteAsync(stream, message);
            }
            finally
            {
                sendLock.Release();
            }
        }
    }

    private async Task ApplyKeyAsync(RemoteKeyCode key)
    {
        switch (key)
        {
            case RemoteKeyCode.KeycodeWakeup:
                IsOn = true;
                await BroadcastAsync(stream => SendStartAsync(stream));
                break;
            case RemoteKeyCode.KeycodeSleep:
                IsOn = false;
                await BroadcastAsync(stream => SendStartAsync(stream));
                break;
            case RemoteKeyCode.KeycodeHome:
                CurrentApp = Launcher;
                await BroadcastAsync(SendAppAsync);
                break;
        }
    }

    private Task SendStartAsync(Stream stream) => SendLockedAsync(stream, new RemoteMessage { RemoteStart = new RemoteStart { Started = IsOn } });

    /// <summary>Wie die echte Shield: die App im Vordergrund gibt es nur, wenn der Client IME (Bit 4) angemeldet hat.</summary>
    private Task SendAppAsync(Stream stream) =>
        _features.TryGetValue(stream, out var features) && (features & 4) != 0
            ? SendLockedAsync(stream, new RemoteMessage { RemoteImeKeyInject = new RemoteImeKeyInject { AppInfo = new RemoteAppInfo { AppPackage = CurrentApp } } })
            : Task.CompletedTask;

    private async Task BroadcastAsync(Func<Stream, Task> send)
    {
        foreach (var stream in _remotes.Keys)
        {
            try
            {
                await send(stream);
            }
            catch (Exception)
            {
            }
        }
    }

    private async Task SendLockedAsync(Stream stream, IMessage message)
    {
        if (!_remotes.TryGetValue(stream, out var sendLock))
        {
            return;
        }
        await sendLock.WaitAsync();
        try
        {
            await WriteAsync(stream, message);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task PingAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            var counter = 0;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PingInterval == Timeout.InfiniteTimeSpan ? TimeSpan.FromMilliseconds(50) : PingInterval, ct);
                if (PingInterval != Timeout.InfiniteTimeSpan)
                {
                    await SendLockedAsync(stream, new RemoteMessage { RemotePingRequest = new RemotePingRequest { Val1 = ++counter } });
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static async Task WriteAsync(Stream stream, IMessage message)
    {
        var body = message.ToByteArray();
        using var buffer = new MemoryStream();
        var length = (uint)body.Length;
        while (length >= 0x80)
        {
            buffer.WriteByte((byte)(length | 0x80));
            length >>= 7;
        }
        buffer.WriteByte((byte)length);
        buffer.Write(body);
        await stream.WriteAsync(buffer.ToArray());
        await stream.FlushAsync();
    }

    private static async Task<byte[]?> ReadAsync(Stream stream)
    {
        var single = new byte[1];
        var length = 0;
        for (var shift = 0; ; shift += 7)
        {
            if (await stream.ReadAsync(single) == 0)
            {
                return null;
            }
            length |= (single[0] & 0x7F) << shift;
            if ((single[0] & 0x80) == 0)
            {
                break;
            }
        }
        var body = new byte[length];
        await stream.ReadExactlyAsync(body);
        return body;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        DropAll();
        _pairingListener.Stop();
        _remoteListener.Stop();
        await Task.WhenAll(_loops);
        _serverCertificate.Dispose();
    }
}
