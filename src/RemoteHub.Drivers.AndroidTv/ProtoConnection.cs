using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Google.Protobuf;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>
/// TLS-Verbindung mit Client-Zertifikat, über die Protobuf-Nachrichten mit Varint-Längenpräfix laufen
/// (Pairing auf Port 6467, Steuerung auf Port 6466). Wie beim webOS-Client liest eine Schleife dauerhaft
/// in einen Kanal; Zeitüberschreitungen gibt es nur beim Warten auf eine Nachricht.
/// </summary>
internal sealed class ProtoConnection : IAsyncDisposable
{
    private const int MaxMessageSize = 1024 * 1024;

    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
    private readonly CancellationTokenSource _readCts = new();
    private readonly Task _readLoop;

    private ProtoConnection(TcpClient tcp, SslStream ssl)
    {
        _tcp = tcp;
        _ssl = ssl;
        ServerCertificate = X509CertificateLoader.LoadCertificate(ssl.RemoteCertificate!.GetRawCertData());
        _readLoop = Task.Run(ReadLoopAsync);
    }

    public X509Certificate2 ServerCertificate { get; }

    public static async Task<ProtoConnection> ConnectAsync(
        string host, int port, X509Certificate2 clientCertificate, TimeSpan timeout, CancellationToken ct)
    {
        var tcp = new TcpClient();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await tcp.ConnectAsync(host, port, timeoutCts.Token);

            var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                ClientCertificates = new X509CertificateCollection { clientCertificate },
                // Das selbstsignierte Zertifikat immer mitschicken, auch wenn das Gerät andere Aussteller nennt
                LocalCertificateSelectionCallback = (_, _, _, _, _) => clientCertificate,
                // Das Gerät hat ebenfalls ein selbstsigniertes Zertifikat: nicht prüfen, nichts nachladen
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
            }, timeoutCts.Token);

            return new ProtoConnection(tcp, ssl);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public async Task SendAsync(IMessage message, CancellationToken ct)
    {
        var body = message.ToByteArray();
        var frame = new byte[5 + body.Length];
        var headerLength = WriteVarint(frame, (uint)body.Length);
        body.CopyTo(frame, headerLength);

        await _writeLock.WaitAsync(ct);
        try
        {
            await _ssl.WriteAsync(frame.AsMemory(0, headerLength + body.Length), ct);
            await _ssl.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<byte[]> ReceiveAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await _incoming.Reader.ReadAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Keine Antwort vom Gerät innerhalb von {timeout.TotalSeconds:F0} s");
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException($"Verbindung beendet: {ex.InnerException?.Message ?? "vom Gerät geschlossen"}", ex.InnerException);
        }
    }

    public IAsyncEnumerable<byte[]> ReadAllAsync(CancellationToken ct) => _incoming.Reader.ReadAllAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await _readCts.CancelAsync();
        await _readLoop;
        _readCts.Dispose();
        await _ssl.DisposeAsync();
        _tcp.Dispose();
        _writeLock.Dispose();
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            var single = new byte[1];
            while (true)
            {
                var length = await ReadVarintAsync(single, _readCts.Token);
                if (length > MaxMessageSize)
                {
                    throw new IOException($"Nachricht zu groß: {length} Bytes");
                }

                var message = new byte[length];
                await _ssl.ReadExactlyAsync(message, _readCts.Token);
                await _incoming.Writer.WriteAsync(message);
            }
        }
        catch (Exception ex)
        {
            _incoming.Writer.TryComplete(ex is OperationCanceledException or EndOfStreamException ? null : ex);
        }
    }

    private async Task<int> ReadVarintAsync(byte[] single, CancellationToken ct)
    {
        var result = 0;
        for (var shift = 0; shift < 32; shift += 7)
        {
            await _ssl.ReadExactlyAsync(single, ct);
            result |= (single[0] & 0x7F) << shift;
            if ((single[0] & 0x80) == 0)
            {
                return result;
            }
        }

        throw new IOException("Ungültige Längenangabe vom Gerät");
    }

    private static int WriteVarint(byte[] buffer, uint value)
    {
        var position = 0;
        while (value >= 0x80)
        {
            buffer[position++] = (byte)(value | 0x80);
            value >>= 7;
        }

        buffer[position++] = (byte)value;
        return position;
    }
}
