using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RemoteHub.Probe.WebOs;

namespace RemoteHub.Probe;

public static class WebOsProbe
{
    private static readonly TimeSpan ButtonGap = TimeSpan.FromMilliseconds(300);

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            throw new UsageException("Aufruf: webos pair|call|button <tv> …");
        }

        var (command, host) = (args[0], args[1]);
        var rest = args[2..];
        return command switch
        {
            "pair" => await PairAsync(host, ct),
            "call" when rest.Length is 1 or 2 => await CallAsync(host, rest[0], rest.Length == 2 ? rest[1] : null, ct),
            "button" when rest.Length > 0 => await ButtonAsync(host, rest, ct),
            "tls" => await TlsAsync(host, ct),
            _ => throw new UsageException($"Ungültiger webos-Aufruf: {string.Join(' ', args)}"),
        };
    }

    private static async Task<int> PairAsync(string host, CancellationToken ct)
    {
        await using var tv = await WebOsConnection.ConnectAsync(host, ct);

        var existingKey = ReadKey(host);
        var key = await tv.RegisterAsync(existingKey, () => Console.WriteLine("Bitte die Anfrage am TV bestätigen (60 s) …"), ct);
        await File.WriteAllTextAsync(KeyFile(host), key, ct);

        Console.WriteLine(key == existingKey ? "Bereits gekoppelt." : "Gekoppelt.");
        Console.WriteLine($"client-key gespeichert in {KeyFile(host)}");
        Console.WriteLine();
        Console.WriteLine("hello:");
        Console.WriteLine(tv.Hello?.ToJsonString(PrettyJson));
        Console.WriteLine("Systeminfo:");
        var info = await tv.RequestAsync("ssap://system/getSystemInfo", null, ct);
        Console.WriteLine(info["payload"]?.ToJsonString(PrettyJson));
        return 0;
    }

    private static async Task<int> CallAsync(string host, string uri, string? json, CancellationToken ct)
    {
        if (!uri.StartsWith("ssap://", StringComparison.Ordinal))
        {
            uri = "ssap://" + uri;
        }

        var payload = json is null ? null : JsonNode.Parse(json)?.AsObject();

        await using var tv = await ConnectRegisteredAsync(host, ct);
        var response = await tv.RequestAsync(uri, payload, ct);
        Console.WriteLine(response.ToJsonString(PrettyJson));
        return response["type"]?.GetValue<string>() == "error" ? 1 : 0;
    }

    private static async Task<int> ButtonAsync(string host, string[] names, CancellationToken ct)
    {
        await using var tv = await ConnectRegisteredAsync(host, ct);
        using var pointer = await tv.OpenPointerSocketAsync(ct);
        foreach (var name in names)
        {
            var button = name.ToUpperInvariant();
            await WebOsConnection.SendButtonAsync(pointer, button, ct);
            Console.WriteLine($"> {button}");
            await Task.Delay(ButtonGap, ct);
        }

        return 0;
    }

    /// <summary>
    /// Diagnose für wss:// auf Port 3001: drei Verbindungen nacheinander mit großzügigem Timeout.
    /// Ist nur die erste langsam, kostet die einmalige Initialisierung (JIT, OpenSSL) die Zeit.
    /// </summary>
    private static async Task<int> TlsAsync(string host, CancellationToken ct)
    {
        var uri = new Uri($"wss://{host}:3001");
        for (var i = 1; i <= 3; i++)
        {
            Console.Write($"{i}. ");
            try
            {
                using var socket = await WebOsConnection.OpenSocketAsync(uri, TimeSpan.FromSeconds(30), ct);
                socket.Abort();
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return 1;
            }
        }

        return 0;
    }

    private static async Task<WebOsConnection> ConnectRegisteredAsync(string host, CancellationToken ct)
    {
        var key = ReadKey(host) ?? throw new UsageException($"Kein client-key für {host}, zuerst 'webos pair {host}' ausführen.");
        var tv = await WebOsConnection.ConnectAsync(host, ct);
        try
        {
            await tv.RegisterAsync(key, () => Console.WriteLine("Der TV fragt erneut nach, bitte bestätigen …"), ct);
            return tv;
        }
        catch
        {
            await tv.DisposeAsync();
            throw;
        }
    }

    private static string KeyFile(string host) => $"webos-{host}.key";

    private static string? ReadKey(string host) =>
        File.Exists(KeyFile(host)) ? File.ReadAllText(KeyFile(host)).Trim() : null;
}
