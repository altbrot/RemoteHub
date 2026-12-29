using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Google.Protobuf;
using Polo.Wire.Protobuf;

namespace RemoteHub.Probe.AndroidTv;

/// <summary>
/// Pairing über Port 6467 (Protokoll „polo“). Ablauf und Prüfsumme wie in androidtvremote2 (pairing.py):
/// pairing_request → options → configuration, dann zeigt das Gerät einen Code aus 6 Hex-Zeichen,
/// aus dem zusammen mit beiden öffentlichen Schlüsseln das Geheimnis berechnet wird.
/// </summary>
internal static class AtvPairing
{
    public const int Port = 6467;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    public static async Task PairAsync(
        string host, X509Certificate2 clientCertificate, string clientName, Func<string?> readCode, CancellationToken ct)
    {
        await using var connection = await ProtoConnection.ConnectAsync(host, Port, clientCertificate, StepTimeout, ct);

        var request = CreateMessage();
        request.PairingRequest = new PairingRequest { ServiceName = "atvremote", ClientName = clientName };
        await ExchangeAsync(connection, request, m => m.PairingRequestAck is not null, "pairing_request_ack", ct);

        var options = CreateMessage();
        options.Options = new Options { PreferredRole = Options.Types.RoleType.Input };
        options.Options.InputEncodings.Add(HexEncoding());
        await ExchangeAsync(connection, options, m => m.Options is not null, "options", ct);

        var configuration = CreateMessage();
        configuration.Configuration = new Configuration { Encoding = HexEncoding(), ClientRole = Options.Types.RoleType.Input };
        await ExchangeAsync(connection, configuration, m => m.ConfigurationAck is not null, "configuration_ack", ct);

        // Jetzt zeigt das Gerät den Code an
        var secret = ComputeSecret(clientCertificate, connection.ServerCertificate, readCode()?.Trim() ?? "");
        var secretMessage = CreateMessage();
        secretMessage.Secret = new Secret { Secret_ = ByteString.CopyFrom(secret) };
        await ExchangeAsync(connection, secretMessage, m => m.SecretAck is not null, "secret_ack", ct);
    }

    /// <summary>SHA-256 über Modulus und Exponent beider Schlüssel und die letzten 4 Hex-Zeichen des Codes.</summary>
    public static byte[] ComputeSecret(X509Certificate2 client, X509Certificate2 server, string code)
    {
        if (code.Length != 6 || !code.All(Uri.IsHexDigit))
        {
            throw new UsageException("Der Code besteht aus genau 6 Zeichen 0–9 und A–F.");
        }

        using var clientKey = client.GetRSAPublicKey() ?? throw new InvalidOperationException("Client-Zertifikat ohne RSA-Schlüssel");
        using var serverKey = server.GetRSAPublicKey() ?? throw new InvalidOperationException("Gerät liefert kein RSA-Zertifikat");
        var clientParameters = clientKey.ExportParameters(includePrivateParameters: false);
        var serverParameters = serverKey.ExportParameters(includePrivateParameters: false);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(TrimLeadingZeros(clientParameters.Modulus!));
        hash.AppendData(TrimLeadingZeros(clientParameters.Exponent!));
        hash.AppendData(TrimLeadingZeros(serverParameters.Modulus!));
        hash.AppendData(TrimLeadingZeros(serverParameters.Exponent!));
        hash.AppendData(Convert.FromHexString(code[2..]));
        var result = hash.GetHashAndReset();

        // Die ersten beiden Zeichen des Codes sind eine Prüfsumme: so fallen Tippfehler vor dem Senden auf
        if (result[0] != Convert.ToByte(code[..2], 16))
        {
            throw new UsageException("Der Code passt nicht (Prüfsumme falsch). Bitte genau abtippen, das Pairing neu starten.");
        }

        return result;
    }

    private static OuterMessage CreateMessage() =>
        new() { ProtocolVersion = 2, Status = OuterMessage.Types.Status.Ok };

    private static Options.Types.Encoding HexEncoding() =>
        new() { Type = Options.Types.Encoding.Types.EncodingType.Hexadecimal, SymbolLength = 6 };

    private static async Task ExchangeAsync(
        ProtoConnection connection, OuterMessage message, Func<OuterMessage, bool> isExpected, string expected, CancellationToken ct)
    {
        await connection.SendAsync(message, ct);
        var response = OuterMessage.Parser.ParseFrom(await connection.ReceiveAsync(StepTimeout, ct));
        if (response.Status != OuterMessage.Types.Status.Ok)
        {
            throw new IOException($"Pairing abgelehnt (Status {response.Status}) beim Warten auf {expected}");
        }

        if (!isExpected(response))
        {
            throw new IOException($"Unerwartete Antwort beim Warten auf {expected}");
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
}
