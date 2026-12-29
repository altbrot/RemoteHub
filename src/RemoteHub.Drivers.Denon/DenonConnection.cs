using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.Denon;

/// <summary>Zeitwerte der Verbindung; Tests verkürzen sie.</summary>
internal sealed record DenonTimings
{
    public static DenonTimings Default { get; } = new();

    /// <summary>Mindestabstand zwischen zwei Befehlen. 250 ms waren in Phase 0 zuverlässig.</summary>
    public TimeSpan CommandGap { get; init; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>So oft fragt der Hub <c>PW?</c>, damit tote Verbindungen auffallen.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Kommt so lange nichts, gilt die Verbindung als tot.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(150);

    /// <summary>Nachfrage nach einem Befehl, weil der AVR nicht jeden Befehl bestätigt.</summary>
    public TimeSpan FollowUpDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public IReadOnlyList<TimeSpan> Backoff { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    public TimeSpan BackoffFor(int attempt) => Backoff[Math.Min(attempt, Backoff.Count - 1)];
}

/// <summary>
/// Dauerhafte Telnet-Verbindung zum AVR: liest Statuszeilen, verbindet sich nach Abbrüchen neu,
/// schickt Befehle mit Mindestabstand. Der AVR erlaubt nur eine Verbindung gleichzeitig.
/// </summary>
internal sealed class DenonConnection : IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _name;
    private readonly DenonTimings _timings;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private NetworkStream? _stream;
    private long _lastWrite;
    private Task? _loop;

    public DenonConnection(string host, int port, string name, DenonTimings timings, ILogger logger)
    {
        _host = host;
        _port = port;
        _name = name;
        _timings = timings;
        _logger = logger;
    }

    public event Action<string>? LineReceived;

    /// <summary>true nach dem Verbinden, false nach dem Trennen.</summary>
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected
    {
        get { lock (_gate) return _stream is not null; }
    }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_stop.Token));

    public async Task SendAsync(string command, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            NetworkStream stream;
            lock (_gate)
            {
                stream = _stream ?? throw new DeviceUnavailableException($"{_name}: keine Verbindung zum AVR ({_host})");
            }

            var wait = _timings.CommandGap - Stopwatch.GetElapsedTime(_lastWrite);
            if (_lastWrite != 0 && wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }

            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r"), ct);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Verbindung ist kaputt: schließen, die Leseschleife verbindet neu
                stream.Dispose();
                throw new DeviceUnavailableException($"{_name}: Senden fehlgeschlagen ({ex.Message})", ex);
            }
            _lastWrite = Stopwatch.GetTimestamp();
            _logger.LogDebug("{Name} > {Command}", _name, command);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                using var client = new TcpClient { NoDelay = true };
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectTimeout.CancelAfter(_timings.ConnectTimeout);
                    try
                    {
                        await client.ConnectAsync(_host, _port, connectTimeout.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException($"keine Antwort innerhalb von {_timings.ConnectTimeout.TotalSeconds:F0} s");
                    }
                }

                var stream = client.GetStream();
                lock (_gate)
                {
                    _stream = stream;
                }
                connected = true;
                if (attempt > 0)
                {
                    _logger.LogInformation("{Name}: wieder verbunden mit {Host}:{Port}", _name, _host, _port);
                }
                else
                {
                    _logger.LogInformation("{Name}: verbunden mit {Host}:{Port}", _name, _host, _port);
                }
                attempt = 0;
                Notify(true);

                await ReadLinesAsync(stream, ct);
                _logger.LogWarning("{Name}: der AVR hat die Verbindung getrennt", _name);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Beim ersten Fehlschlag warnen, danach leiser, damit ein ausgeschalteter AVR das Log nicht flutet
                var level = connected || attempt == 0 ? LogLevel.Warning : LogLevel.Debug;
                _logger.Log(level, "{Name}: Verbindung zu {Host}:{Port} fehlgeschlagen: {Message}", _name, _host, _port, ex.Message);
            }
            finally
            {
                lock (_gate)
                {
                    _stream = null;
                }
                // Auch nach einem gescheiterten ersten Versuch, damit die Oberfläche „nicht erreichbar“ zeigt
                Notify(false);
            }

            try
            {
                await Task.Delay(_timings.BackoffFor(attempt++), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReadLinesAsync(NetworkStream stream, CancellationToken ct)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var keepAlive = KeepAliveAsync(connection.Token);
        try
        {
            var buffer = new byte[1024];
            var line = new StringBuilder();
            while (true)
            {
                int read;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    idle.CancelAfter(_timings.IdleTimeout);
                    try
                    {
                        read = await stream.ReadAsync(buffer, idle.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException($"seit {_timings.IdleTimeout.TotalSeconds:F0} s keine Meldung");
                    }
                }
                if (read == 0)
                {
                    return;
                }

                // Latin-1: einzelne Meldungen (z. B. Sendernamen) enthalten Umlaute, ASCII würde sie verstümmeln
                foreach (var c in Encoding.Latin1.GetString(buffer, 0, read))
                {
                    if (c == '\r')
                    {
                        if (line.Length > 0)
                        {
                            Dispatch(line.ToString());
                        }
                        line.Clear();
                    }
                    else if (c != '\n')
                    {
                        line.Append(c);
                    }
                }
            }
        }
        finally
        {
            await connection.CancelAsync();
            await keepAlive;
        }
    }

    private async Task KeepAliveAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_timings.KeepAlive);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await SendAsync("PW?", ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (DeviceUnavailableException)
        {
            // Die Leseschleife bemerkt den Abbruch selbst
        }
    }

    private void Dispatch(string line)
    {
        _logger.LogDebug("{Name} < {Line}", _name, line);
        try
        {
            LineReceived?.Invoke(line);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Name}: Fehler beim Verarbeiten von {Line}", _name, line);
        }
    }

    private void Notify(bool connected)
    {
        try
        {
            ConnectionChanged?.Invoke(connected);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Name}: Fehler beim Verbindungswechsel", _name);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        lock (_gate)
        {
            _stream?.Dispose();
        }
        if (_loop is not null)
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
