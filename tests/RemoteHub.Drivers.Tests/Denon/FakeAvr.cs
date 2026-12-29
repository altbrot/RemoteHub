using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace RemoteHub.Drivers.Tests.Denon;

/// <summary>Nachgebildeter AVR: nimmt Telnet-Verbindungen an, schreibt Befehle mit und schickt Statuszeilen.</summary>
public sealed class FakeAvr : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;
    private TcpClient? _client;

    public FakeAvr()
    {
        _listener.Start();
        _accept = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Empfangene Befehle mit Zeitpunkt.</summary>
    public Channel<(string Command, DateTime At)> Received { get; } = Channel.CreateUnbounded<(string, DateTime)>();

    public int Connections { get; private set; }

    /// <summary>Antworten auf Abfragen; fehlt ein Eintrag, kommt nichts zurück.</summary>
    public Dictionary<string, string[]> Answers { get; } = new()
    {
        ["ZM?"] = ["ZMOFF"],
        ["SI?"] = ["SISAT/CBL"],
        ["MV?"] = ["MV30", "MVMAX 80"],
        ["MU?"] = ["MUOFF"],
        ["PW?"] = ["PWSTANDBY"],
    };

    public async Task<string> NextCommandAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        return (await Received.Reader.ReadAsync(cts.Token)).Command;
    }

    /// <summary>Liest Befehle, bis <paramref name="command"/> kommt; gibt alle gelesenen zurück.</summary>
    public async Task<List<(string Command, DateTime At)>> WaitForAsync(string command, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        var seen = new List<(string, DateTime)>();
        while (true)
        {
            var item = await Received.Reader.ReadAsync(cts.Token);
            seen.Add(item);
            if (item.Command == command)
            {
                return seen;
            }
        }
    }

    public async Task SendAsync(string line)
    {
        var client = _client ?? throw new InvalidOperationException("Kein Client verbunden");
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(line + "\r"));
    }

    /// <summary>Trennt den Client, wie es der AVR z. B. beim Neustart tut.</summary>
    public void Drop()
    {
        _client?.Dispose();
        _client = null;
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                // Wie der echte AVR: nur eine Verbindung, eine neue ersetzt die alte
                _client?.Dispose();
                _client = client;
                Connections++;
                _ = ReadLoopAsync(client);
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
        }
    }

    private async Task ReadLoopAsync(TcpClient client)
    {
        var buffer = new byte[256];
        var line = new StringBuilder();
        try
        {
            var stream = client.GetStream();
            while (true)
            {
                var read = await stream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return;
                }
                foreach (var c in Encoding.ASCII.GetString(buffer, 0, read))
                {
                    if (c != '\r')
                    {
                        line.Append(c);
                        continue;
                    }
                    var command = line.ToString();
                    line.Clear();
                    Received.Writer.TryWrite((command, DateTime.UtcNow));
                    if (Answers.TryGetValue(command, out var answers))
                    {
                        foreach (var answer in answers)
                        {
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\r"), _stop.Token);
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // Verbindung weg
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _client?.Dispose();
        _listener.Stop();
        await _accept;
    }
}
