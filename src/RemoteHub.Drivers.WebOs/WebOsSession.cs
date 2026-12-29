using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace RemoteHub.Drivers.WebOs;

/// <summary>Der gespeicherte client-key passt nicht (mehr), der TV fragt am Bildschirm nach.</summary>
internal sealed class WebOsPairingRequiredException() : Exception("Der TV verlangt ein neues Koppeln");

/// <summary>
/// Eine SSAP-Verbindung (WebSocket) zum TV: Anfragen mit Antwort, Abonnements, Pointer-Socket für Tasten.
/// Ablauf wie in aiowebostv: verbinden, registrieren (signiertes Manifest, sonst unsigniert), dann Anfragen.
/// Der C1 beantwortet „hello“ nicht, deshalb direkt registrieren.
/// </summary>
internal sealed class WebOsSession : IAsyncDisposable
{
    public const string RegisterId = "register_0";

    // Der TV hat ein Zertifikat der LG-eigenen CA. Nicht prüfen und vor allem keine fehlenden
    // Zertifikate aus dem Netz nachladen (AIA): das kann bis zur Zeitüberschreitung hängen.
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
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode>> _pending = new();
    private readonly ConcurrentDictionary<string, Action<JsonNode>> _subscriptions = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _receiveLoop;
    private ClientWebSocket? _pointer;
    private int _nextId;

    private WebOsSession(ClientWebSocket socket, Uri uri)
    {
        _socket = socket;
        Uri = uri;
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    public Uri Uri { get; }

    /// <summary>Endet, wenn die Verbindung weg ist; liefert den Grund (oder null beim eigenen Schließen).</summary>
    public Task<Exception?> Closed => _closed.Task;

    /// <summary>Versucht die Adressen der Reihe nach; liefert die erste, die klappt.</summary>
    public static async Task<WebOsSession> ConnectAsync(IReadOnlyList<Uri> candidates, TimeSpan timeout, CancellationToken ct)
    {
        var errors = new List<string>();
        foreach (var uri in candidates)
        {
            var socket = new ClientWebSocket();
            var watch = Stopwatch.StartNew();
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeout);
                await socket.ConnectAsync(uri, Invoker, timeoutCts.Token);
                return new WebOsSession(socket, uri);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                socket.Dispose();
                errors.Add($"{uri} nach {watch.ElapsedMilliseconds} ms: {Describe(ex)}");
            }
        }
        throw new IOException("Keine Verbindung: " + string.Join("; ", errors));
    }

    /// <summary>
    /// Registriert den Client. Ohne gültigen Schlüssel fragt der TV nach: mit <paramref name="promptTimeout"/>
    /// wird so lange gewartet, ohne gibt es sofort <see cref="WebOsPairingRequiredException"/>.
    /// </summary>
    public async Task<string> RegisterAsync(string? clientKey, TimeSpan? promptTimeout, TimeSpan timeout, CancellationToken ct)
    {
        var response = await RegisterOnceAsync(clientKey, signed: true, timeout, ct);
        if (TypeOf(response) == "error")
        {
            // Neuere Firmware lehnt die Signatur des Manifests ab
            response = await RegisterOnceAsync(clientKey, signed: false, timeout, ct);
        }

        if (TypeOf(response) == "response" && response["payload"]?["pairingType"]?.GetValue<string>() == "PROMPT")
        {
            if (promptTimeout is null)
            {
                throw new WebOsPairingRequiredException();
            }
            var registered = Expect(RegisterId);
            response = await WaitAsync(registered, RegisterId, promptTimeout.Value, ct);
        }

        if (TypeOf(response) == "error")
        {
            throw new IOException($"Registrierung abgelehnt: {response["error"]}");
        }
        var key = TypeOf(response) == "registered" ? response["payload"]?["client-key"]?.GetValue<string>() ?? clientKey : clientKey;
        return key ?? throw new IOException($"Kein client-key erhalten: {response.ToJsonString()}");
    }

    private async Task<JsonNode> RegisterOnceAsync(string? clientKey, bool signed, TimeSpan timeout, CancellationToken ct)
    {
        var answer = Expect(RegisterId);
        await SendAsync(WebOsManifest.CreateRegistration(clientKey, signed), ct);
        return await WaitAsync(answer, RegisterId, timeout, ct);
    }

    /// <summary>Anfrage mit Antwort. Fehlerantworten des TVs werden zur Ausnahme.</summary>
    public async Task<JsonNode> RequestAsync(string uri, JsonObject? payload, TimeSpan timeout, CancellationToken ct)
    {
        var id = $"req_{Interlocked.Increment(ref _nextId)}";
        var answer = Expect(id);
        await SendAsync(new JsonObject { ["id"] = id, ["type"] = "request", ["uri"] = uri, ["payload"] = payload ?? new JsonObject() }, ct);
        var response = await WaitAsync(answer, id, timeout, ct);
        if (TypeOf(response) == "error" || response["payload"]?["returnValue"]?.GetValue<bool>() == false)
        {
            var message = response["error"]?.ToString() ?? response["payload"]?["errorText"]?.ToString() ?? response.ToJsonString();
            throw new IOException($"{uri}: {message}");
        }
        return response["payload"] ?? new JsonObject();
    }

    /// <summary>Abonniert Änderungen; der Handler bekommt jede Meldung (auch die erste Antwort) als payload.</summary>
    public async Task SubscribeAsync(string uri, Action<JsonNode> handler, CancellationToken ct)
    {
        var id = $"sub_{Interlocked.Increment(ref _nextId)}";
        _subscriptions[id] = handler;
        await SendAsync(new JsonObject { ["id"] = id, ["type"] = "subscribe", ["uri"] = uri, ["payload"] = new JsonObject() }, ct);
    }

    /// <summary>Taste über den zweiten WebSocket (Pointer), z. B. UP, ENTER, BACK, HOME.</summary>
    public async Task SendButtonAsync(string name, TimeSpan timeout, CancellationToken ct)
    {
        if (_pointer is not { State: WebSocketState.Open })
        {
            _pointer?.Dispose();
            var payload = await RequestAsync("ssap://com.webos.service.networkinput/getPointerInputSocket", null, timeout, ct);
            var path = payload["socketPath"]?.GetValue<string>() ?? throw new IOException("Keine socketPath vom TV");
            var pointer = new ClientWebSocket();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await pointer.ConnectAsync(new Uri(path), Invoker, timeoutCts.Token);
            _pointer = pointer;
        }
        await _pointer.SendAsync(Encoding.UTF8.GetBytes($"type:button\nname:{name}\n\n"), WebSocketMessageType.Text, true, ct);
    }

    private TaskCompletionSource<JsonNode> Expect(string id)
    {
        var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        return answer;
    }

    private async Task<JsonNode> WaitAsync(TaskCompletionSource<JsonNode> answer, string id, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await answer.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Keine Antwort vom TV auf '{id}' innerhalb von {timeout.TotalSeconds:F0} s");
        }
        finally
        {
            _pending.TryRemove(new KeyValuePair<string, TaskCompletionSource<JsonNode>>(id, answer));
        }
    }

    private async Task SendAsync(JsonNode message, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, ct);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
        {
            throw new IOException($"Senden an den TV fehlgeschlagen: {ex.Message}", ex);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // Ein abgebrochenes ReceiveAsync bricht den ganzen WebSocket ab. Deshalb liest diese Schleife dauerhaft,
    // Zeitüberschreitungen gibt es nur beim Warten auf eine Antwort.
    private async Task ReceiveLoopAsync()
    {
        Exception? reason = null;
        try
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, _closing.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    reason = new IOException($"TV hat die Verbindung geschlossen ({result.CloseStatusDescription})");
                    return;
                }
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }
                var node = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
                message.SetLength(0);
                if (node is not null)
                {
                    Dispatch(node);
                }
            }
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            reason = ex;
        }
        finally
        {
            var error = reason ?? new IOException("Verbindung beendet");
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(error);
            }
            _closed.TrySetResult(reason);
        }
    }

    private void Dispatch(JsonNode message)
    {
        var id = message["id"]?.GetValue<string>();
        if (id is null)
        {
            return;
        }
        if (_subscriptions.TryGetValue(id, out var handler))
        {
            if (TypeOf(message) != "error" && message["payload"] is { } payload)
            {
                try
                {
                    handler(payload);
                }
                catch (Exception)
                {
                    // Ein fehlerhafter Handler darf die Empfangsschleife nicht beenden; das Gerät protokolliert selbst
                }
            }
            return;
        }
        if (_pending.TryGetValue(id, out var answer))
        {
            answer.TrySetResult(message);
        }
    }

    private static string? TypeOf(JsonNode message) => message["type"]?.GetValue<string>();

    /// <summary>Ganze Fehlerkette, damit z. B. die eigentliche TLS-Meldung sichtbar wird.</summary>
    private static string Describe(Exception ex)
    {
        var messages = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            messages.Add(e is OperationCanceledException ? "Zeitüberschreitung" : e.Message);
        }
        return string.Join(" → ", messages.Distinct());
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
            }
            catch (Exception)
            {
                // Beim Beenden egal
            }
        }
        await _closing.CancelAsync();
        await _receiveLoop;
        _pointer?.Dispose();
        _socket.Dispose();
    }
}
