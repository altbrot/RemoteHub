using System.Diagnostics;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace RemoteHub.Probe.WebOs;

/// <summary>
/// Minimaler SSAP-Client für LG webOS über WebSocket. Ablauf wie in aiowebostv:
/// hello → Systeminfo → Registrierung (signiert, sonst unsigniert) → Anfragen.
/// </summary>
internal sealed class WebOsConnection : IAsyncDisposable
{
    public const string RegisterId = "register_0";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PairingTimeout = TimeSpan.FromSeconds(60);

    // Der TV hat ein Zertifikat der LG-eigenen CA. Wir prüfen es nicht und laden vor allem keine
    // fehlenden Zertifikate aus dem Netz nach (AIA): das kann bis zur Zeitüberschreitung hängen.
    private static readonly HttpMessageInvoker Invoker = new(new SocketsHttpHandler
    {
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
            CertificateChainPolicy = new X509ChainPolicy
            {
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck,
            },
        },
    });

    private readonly ClientWebSocket _socket;
    // Ein abgebrochenes ReceiveAsync bricht den ganzen WebSocket ab. Deshalb liest eine Schleife dauerhaft
    // in diesen Kanal, und Zeitüberschreitungen gibt es nur beim Lesen aus dem Kanal.
    private readonly Channel<JsonNode> _incoming = Channel.CreateUnbounded<JsonNode>();
    private readonly CancellationTokenSource _receiveCts = new();
    private readonly Task _receiveLoop;
    private int _nextId;

    private WebOsConnection(ClientWebSocket socket, Uri uri)
    {
        _socket = socket;
        Uri = uri;
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    public Uri Uri { get; }

    public JsonNode? Hello { get; private set; }

    public static async Task<WebOsConnection> ConnectAsync(string host, CancellationToken ct)
    {
        // Neuere Firmware erzwingt wss:// auf 3001, ältere kann nur ws:// auf 3000
        Uri[] candidates = [new($"wss://{host}:3001"), new($"ws://{host}:3000")];
        Exception? lastError = null;
        foreach (var uri in candidates)
        {
            try
            {
                var socket = await OpenSocketAsync(uri, ConnectTimeout, ct);
                return new WebOsConnection(socket, uri);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastError = ex;
            }
        }

        throw new IOException($"Keine Verbindung zu {host} auf Port 3001 oder 3000: {lastError?.Message}", lastError);
    }

    /// <summary>Baut nur den WebSocket auf (TCP, ggf. TLS, HTTP-Upgrade) und meldet die Dauer.</summary>
    public static async Task<ClientWebSocket> OpenSocketAsync(Uri uri, TimeSpan timeout, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await socket.ConnectAsync(uri, Invoker, timeoutCts.Token);
            Console.Error.WriteLine($"{uri} verbunden nach {stopwatch.ElapsedMilliseconds} ms");
            return socket;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            socket.Dispose();
            Console.Error.WriteLine($"{uri} fehlgeschlagen nach {stopwatch.ElapsedMilliseconds} ms: {Describe(ex)}");
            throw;
        }
    }

    /// <summary>Ganze Fehlerkette, damit z. B. die eigentliche TLS-Meldung von OpenSSL sichtbar wird.</summary>
    private static string Describe(Exception ex)
    {
        var messages = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            messages.Add(e is OperationCanceledException ? "Zeitüberschreitung" : e.Message);
        }

        return string.Join(" → ", messages.Distinct());
    }

    /// <summary>Registriert den Client und liefert den client-key. Ohne gültigen Key fragt der TV nach.</summary>
    public async Task<string> RegisterAsync(string? clientKey, Action onPrompt, CancellationToken ct)
    {
        // Ältere Firmware kennt "hello" nicht; dann ohne weitermachen
        await SendAsync(new JsonObject { ["id"] = "hello", ["type"] = "hello", ["payload"] = new JsonObject() }, ct);
        try
        {
            Hello = (await ReceiveForIdAsync("hello", HelloTimeout, ct))["payload"];
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("Keine Antwort auf 'hello', versuche die Registrierung trotzdem …");
        }

        // Neuere webOS-Versionen erwarten die Systeminfo vor der Registrierung; Fehler sind hier egal
        try
        {
            await RequestAsync("ssap://system/getSystemInfo", null, ct);
        }
        catch (TimeoutException)
        {
        }

        var response = await SendRegistrationAsync(clientKey, signed: true, ct);
        if (TypeOf(response) == "error")
        {
            response = await SendRegistrationAsync(clientKey, signed: false, ct);
        }

        if (TypeOf(response) == "response" && response["payload"]?["pairingType"]?.GetValue<string>() == "PROMPT")
        {
            onPrompt();
            response = await ReceiveForIdAsync(RegisterId, PairingTimeout, ct);
        }

        if (TypeOf(response) == "error")
        {
            throw new IOException($"Registrierung abgelehnt: {response["error"]}");
        }

        var key = TypeOf(response) == "registered"
            ? response["payload"]?["client-key"]?.GetValue<string>() ?? clientKey
            : clientKey;
        return key ?? throw new IOException($"Kein client-key erhalten: {response.ToJsonString()}");
    }

    public async Task<JsonNode> RequestAsync(string uri, JsonObject? payload, CancellationToken ct)
    {
        var id = $"req_{Interlocked.Increment(ref _nextId)}";
        await SendAsync(new JsonObject
        {
            ["id"] = id,
            ["type"] = "request",
            ["uri"] = uri,
            ["payload"] = payload ?? new JsonObject(),
        }, ct);
        return await ReceiveForIdAsync(id, ReceiveTimeout, ct);
    }

    /// <summary>Öffnet den zweiten WebSocket für Navigationstasten (type:button).</summary>
    public async Task<ClientWebSocket> OpenPointerSocketAsync(CancellationToken ct)
    {
        var response = await RequestAsync("ssap://com.webos.service.networkinput/getPointerInputSocket", null, ct);
        var path = response["payload"]?["socketPath"]?.GetValue<string>()
            ?? throw new IOException($"Keine socketPath in der Antwort: {response.ToJsonString()}");

        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(path), Invoker, ct);
        return socket;
    }

    public static Task SendButtonAsync(ClientWebSocket pointerSocket, string name, CancellationToken ct) =>
        pointerSocket.SendAsync(Encoding.UTF8.GetBytes($"type:button\nname:{name}\n\n"), WebSocketMessageType.Text, true, ct);

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                // Nur das eigene Close senden; das Empfangen erledigt die Leseschleife
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
            }
            catch (Exception)
            {
                // Beim Beenden egal
            }
        }

        await _receiveCts.CancelAsync();
        await _receiveLoop;
        _receiveCts.Dispose();
        _socket.Dispose();
    }

    private async Task<JsonNode> SendRegistrationAsync(string? clientKey, bool signed, CancellationToken ct)
    {
        await SendAsync(WebOsManifest.CreateRegistration(clientKey, signed), ct);
        return await ReceiveForIdAsync(RegisterId, ReceiveTimeout, ct);
    }

    private Task SendAsync(JsonNode message, CancellationToken ct) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, ct);

    private async Task<JsonNode> ReceiveForIdAsync(string id, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var message = await _incoming.Reader.ReadAsync(timeoutCts.Token);
                if (message["id"]?.GetValue<string>() == id)
                {
                    return message;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Keine Antwort vom TV auf '{id}' innerhalb von {timeout.TotalSeconds:F0} s");
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException($"Verbindung zum TV beendet: {ex.InnerException?.Message ?? "ohne Grund"}", ex.InnerException);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (true)
            {
                var message = await ReceiveAsync(_receiveCts.Token);
                await _incoming.Writer.WriteAsync(message);
            }
        }
        catch (Exception ex)
        {
            _incoming.Writer.TryComplete(ex is OperationCanceledException ? null : ex);
        }
    }

    private async Task<JsonNode> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException($"TV hat die Verbindung geschlossen: {result.CloseStatusDescription}");
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return JsonNode.Parse(message.ToArray()) ?? throw new IOException("Leere Nachricht vom TV");
            }
        }
    }

    private static string? TypeOf(JsonNode message) => message["type"]?.GetValue<string>();
}
