using System.Net.Sockets;
using System.Text;

namespace RemoteHub.Probe;

/// <summary>
/// Denon/Marantz-Steuerprotokoll: ASCII-Befehle mit CR am Ende, z. B. PWON, SISAT/CBL, MV25, Abfragen mit "?".
/// Telnet erlaubt nur eine Verbindung gleichzeitig, eine laufende HA-Integration kann blockieren.
/// </summary>
public static class DenonProbe
{
    private static readonly TimeSpan CommandGap = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ResponseWait = TimeSpan.FromSeconds(1.5);

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var useHttp = false;
        int? port = null;
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--http":
                    useHttp = true;
                    break;
                case "--port" when i + 1 < args.Length:
                    port = int.Parse(args[++i]);
                    break;
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count < 2)
        {
            throw new UsageException("Aufruf: denon <ip> <befehl>... [--http] [--port n]");
        }

        var host = positional[0];
        var commands = positional[1..];

        return useHttp
            ? await SendHttpAsync(host, port ?? 8080, commands, ct)
            : await SendTelnetAsync(host, port ?? 23, commands, ct);
    }

    private static async Task<int> SendTelnetAsync(string host, int port, List<string> commands, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, ct);
        await using var stream = client.GetStream();
        Console.WriteLine($"Verbunden mit {host}:{port} (Telnet)");

        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reader = ReadResponsesAsync(stream, readCts.Token);

        foreach (var command in commands)
        {
            Console.WriteLine($"> {command}");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r"), ct);
            await Task.Delay(CommandGap, ct);
        }

        await Task.Delay(ResponseWait, ct);
        await readCts.CancelAsync();
        await reader;
        return 0;
    }

    private static async Task ReadResponsesAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[1024];
        var line = new StringBuilder();
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                {
                    return;
                }

                foreach (var c in Encoding.ASCII.GetString(buffer, 0, read))
                {
                    if (c == '\r')
                    {
                        Console.WriteLine($"< {line}");
                        line.Clear();
                    }
                    else
                    {
                        line.Append(c);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<int> SendHttpAsync(string host, int port, List<string> commands, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var failed = false;
        foreach (var command in commands)
        {
            var url = $"http://{host}:{port}/goform/formiPhoneAppDirect.xml?{command.Replace(" ", "%20")}";
            using var response = await http.GetAsync(url, ct);
            Console.WriteLine($"> {command}  →  HTTP {(int)response.StatusCode}");
            failed |= !response.IsSuccessStatusCode;
            await Task.Delay(CommandGap, ct);
        }

        if (commands.Any(c => c.EndsWith('?')))
        {
            Console.WriteLine("Hinweis: Abfragen liefern über HTTP keine Antwort, dafür Telnet verwenden.");
        }

        return failed ? 1 : 0;
    }
}
