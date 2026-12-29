using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Google.Protobuf;
using Polo.Wire.Protobuf;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>
/// Pairing über Port 6467 (Protokoll „polo“), Ablauf und Prüfsumme wie in androidtvremote2 (pairing.py).
/// <see cref="StartAsync"/> tauscht pairing_request, options und configuration aus; danach zeigt das Gerät
/// einen Code aus 6 Hex-Zeichen. Die Verbindung bleibt offen, bis <see cref="CompleteAsync"/> den Code bringt.
/// </summary>
internal sealed class AtvPairingSession : IAsyncDisposable
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    private readonly ProtoConnection _connection;
    private readonly X509Certificate2 _clientCertificate;

    private AtvPairingSession(ProtoConnection connection, X509Certificate2 clientCertificate)
    {
        _connection = connection;
        _clientCertificate = clientCertificate;
    }

    public static async Task<AtvPairingSession> StartAsync(
        string host, int port, X509Certificate2 clientCertificate, string clientName, TimeSpan timeout, CancellationToken ct)
    {
        var connection = await ProtoConnection.ConnectAsync(host, port, clientCertificate, timeout, ct);
        var session = new AtvPairingSession(connection, clientCertificate);
        try
        {
            var request = CreateMessage();
            request.PairingRequest = new PairingRequest { ServiceName = "atvremote", ClientName = clientName };
            await session.ExchangeAsync(request, m => m.PairingRequestAck is not null, "pairing_request_ack", ct);

            var options = CreateMessage();
            options.Options = new Options { PreferredRole = Options.Types.RoleType.Input };
            options.Options.InputEncodings.Add(HexEncoding());
            await session.ExchangeAsync(options, m => m.Options is not null, "options", ct);

            var configuration = CreateMessage();
            configuration.Configuration = new Configuration { Encoding = HexEncoding(), ClientRole = Options.Types.RoleType.Input };
            await session.ExchangeAsync(configuration, m => m.ConfigurationAck is not null, "configuration_ack", ct);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Schickt das Geheimnis zum Code. Ein Tippfehler fällt an der Prüfsumme auf, bevor etwas gesendet wird;
    /// die Verbindung bleibt dann offen und der Code kann erneut eingegeben werden.
    /// </summary>
    public async Task CompleteAsync(string code, CancellationToken ct)
    {
        var secret = ComputeSecret(_clientCertificate, _connection.ServerCertificate, code);
        var message = CreateMessage();
        message.Secret = new Secret { Secret_ = ByteString.CopyFrom(secret) };
        await ExchangeAsync(message, m => m.SecretAck is not null, "secret_ack", ct);
    }

    /// <summary>SHA-256 über Modulus und Exponent beider Schlüssel und die letzten 4 Hex-Zeichen des Codes.</summary>
    public static byte[] ComputeSecret(X509Certificate2 client, X509Certificate2 server, string code)
    {
        code = code.Trim().ToUpperInvariant();
        if (code.Length != 6 || !code.All(Uri.IsHexDigit))
        {
            throw new ValidationException("Code", "Der Code besteht aus genau 6 Zeichen 0–9 und A–F");
        }

        using var clientKey = client.GetRSAPublicKey() ?? throw new InvalidOperationException("Client-Zertifikat ohne RSA-Schlüssel");
        using var serverKey = server.GetRSAPublicKey() ?? throw new IOException("Das Gerät liefert kein RSA-Zertifikat");
        var clientParameters = clientKey.ExportParameters(includePrivateParameters: false);
        var serverParameters = serverKey.ExportParameters(includePrivateParameters: false);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(TrimLeadingZeros(clientParameters.Modulus!));
        hash.AppendData(TrimLeadingZeros(clientParameters.Exponent!));
        hash.AppendData(TrimLeadingZeros(serverParameters.Modulus!));
        hash.AppendData(TrimLeadingZeros(serverParameters.Exponent!));
        hash.AppendData(Convert.FromHexString(code[2..]));
        var result = hash.GetHashAndReset();

        // Die ersten beiden Zeichen des Codes sind eine Prüfsumme
        if (result[0] != Convert.ToByte(code[..2], 16))
        {
            throw new ValidationException("Code", "Der Code passt nicht. Bitte genau abtippen.");
        }
        return result;
    }

    private static OuterMessage CreateMessage() => new() { ProtocolVersion = 2, Status = OuterMessage.Types.Status.Ok };

    private static Options.Types.Encoding HexEncoding() =>
        new() { Type = Options.Types.Encoding.Types.EncodingType.Hexadecimal, SymbolLength = 6 };

    private async Task ExchangeAsync(OuterMessage message, Func<OuterMessage, bool> isExpected, string expected, CancellationToken ct)
    {
        await _connection.SendAsync(message, ct);
        var response = OuterMessage.Parser.ParseFrom(await _connection.ReceiveAsync(StepTimeout, ct));
        if (response.Status != OuterMessage.Types.Status.Ok)
        {
            throw new IOException($"Das Gerät hat das Koppeln abgelehnt (Status {response.Status}, erwartet {expected})");
        }
        if (!isExpected(response))
        {
            throw new IOException($"Unerwartete Antwort des Geräts, erwartet {expected}");
        }
    }

    private static byte[] TrimLeadingZeros(byte[] value)
    {
        var start = 0;
        while (start < value.Length - 1 && value[start] == 0)
        {
            start++;
        }
        return value[start..];
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
