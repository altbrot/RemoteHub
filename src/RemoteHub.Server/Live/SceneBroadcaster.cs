using Microsoft.AspNetCore.SignalR;
using RemoteHub.Contracts;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Server.Live;

/// <summary>
/// Schickt Fortschritt und aktive Szene an alle Oberflächen. Schnell aufeinanderfolgende Änderungen werden
/// zusammengefasst, es geht immer der neueste Stand raus.
/// </summary>
public sealed class SceneBroadcaster(
    SceneRunner runner,
    SceneService scenes,
    IHubContext<LiveHub> hub,
    ILogger<SceneBroadcaster> logger) : BackgroundService
{
    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(50);
    private readonly SemaphoreSlim _signal = new(0, 1);
    private volatile bool _statusChanged;
    private volatile bool _scenesChanged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        runner.StatusChanged += OnStatusChanged;
        scenes.ScenesChanged += OnScenesChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _signal.WaitAsync(stoppingToken);
                await Task.Delay(Coalesce, stoppingToken);
                if (_scenesChanged)
                {
                    _scenesChanged = false;
                    await SendAsync(LiveHubMethods.ScenesChanged, null, stoppingToken);
                }
                if (_statusChanged)
                {
                    _statusChanged = false;
                    await SendAsync(LiveHubMethods.SceneStatus, runner.Status, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            runner.StatusChanged -= OnStatusChanged;
            scenes.ScenesChanged -= OnScenesChanged;
        }
    }

    private void OnStatusChanged(SceneStatus status)
    {
        _statusChanged = true;
        Signal();
    }

    private void OnScenesChanged()
    {
        _scenesChanged = true;
        Signal();
    }

    private void Signal()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Schon angestoßen
        }
    }

    private async Task SendAsync(string method, object? payload, CancellationToken ct)
    {
        try
        {
            if (payload is null)
            {
                await hub.Clients.All.SendAsync(method, ct);
            }
            else
            {
                await hub.Clients.All.SendAsync(method, payload, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Live-Meldung {Method} konnte nicht verschickt werden", method);
        }
    }
}
