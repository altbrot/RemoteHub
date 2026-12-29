using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using RemoteHub.Contracts;

namespace RemoteHub.Web.Services;

/// <summary>
/// Eine gemeinsame SignalR-Verbindung für die ganze Oberfläche. Verbindet sich nach Abbrüchen
/// selbst neu, ohne aufzugeben (das Handy ist oft kurz weg).
/// </summary>
public sealed class LiveConnection : IAsyncDisposable
{
    private readonly HubConnection _hub;
    private readonly CancellationTokenSource _disposed = new();
    private Task? _starting;

    public LiveConnection(NavigationManager navigation)
    {
        _hub = new HubConnectionBuilder()
            .WithUrl(navigation.ToAbsoluteUri(LiveHubMethods.Path))
            .WithAutomaticReconnect(new RetryForever())
            .Build();

        _hub.On<LiveTick>(LiveHubMethods.Tick, tick => Tick?.Invoke(tick));
        _hub.On<DeviceInfo>(LiveHubMethods.DeviceChanged, device => DeviceChanged?.Invoke(device));
        _hub.On<int>(LiveHubMethods.DeviceRemoved, id => DeviceRemoved?.Invoke(id));
        _hub.On<SceneStatus>(LiveHubMethods.SceneStatus, status => SceneStatus?.Invoke(status));
        _hub.On(LiveHubMethods.ScenesChanged, () => ScenesChanged?.Invoke());
        _hub.On(LiveHubMethods.RemotesChanged, () => RemotesChanged?.Invoke());
        _hub.On<RemoteButtonEvent>(LiveHubMethods.RemoteButton, e => RemoteButton?.Invoke(e));
        _hub.Reconnecting += _ => Notify();
        _hub.Reconnected += _ =>
        {
            Notify();
            // Während der Unterbrechung verpasste Änderungen nachladen
            Reconnected?.Invoke();
            return Task.CompletedTask;
        };
        _hub.Closed += _ => Notify();
    }

    public event Action<LiveTick>? Tick;

    public event Action<DeviceInfo>? DeviceChanged;

    public event Action<int>? DeviceRemoved;

    /// <summary>Aktive Szene oder Fortschritt eines Ablaufs.</summary>
    public event Action<SceneStatus>? SceneStatus;

    /// <summary>Szenen wurden angelegt, geändert oder gelöscht.</summary>
    public event Action? ScenesChanged;

    /// <summary>Fernbedienung angesteckt, abgezogen, übernommen oder geändert.</summary>
    public event Action? RemotesChanged;

    /// <summary>Taste an einer verwendeten Fernbedienung.</summary>
    public event Action<RemoteButtonEvent>? RemoteButton;

    public event Action? Reconnected;

    /// <summary>Verbindungszustand hat sich geändert.</summary>
    public event Action? StateChanged;

    public HubConnectionState State => _hub.State;

    public bool IsConnected => _hub.State == HubConnectionState.Connected;

    /// <summary>Startet die Verbindung, falls nötig. Scheitert der erste Aufbau, wird es im Hintergrund weiter versucht.</summary>
    public Task EnsureStartedAsync() => _starting ??= StartWithRetryAsync();

    private async Task StartWithRetryAsync()
    {
        var attempt = 0;
        while (!_disposed.IsCancellationRequested && _hub.State == HubConnectionState.Disconnected)
        {
            try
            {
                await _hub.StartAsync(_disposed.Token);
                await Notify();
                return;
            }
            catch (Exception) when (!_disposed.IsCancellationRequested)
            {
                await Notify();
                await Task.Delay(RetryForever.Delay(attempt++), _disposed.Token);
            }
        }
    }

    private Task Notify()
    {
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        await _hub.DisposeAsync();
    }

    private sealed class RetryForever : IRetryPolicy
    {
        public static TimeSpan Delay(int attempt) => attempt switch
        {
            0 => TimeSpan.Zero,
            1 => TimeSpan.FromSeconds(2),
            2 => TimeSpan.FromSeconds(5),
            _ => TimeSpan.FromSeconds(10),
        };

        public TimeSpan? NextRetryDelay(RetryContext retryContext) => Delay((int)retryContext.PreviousRetryCount);
    }
}
