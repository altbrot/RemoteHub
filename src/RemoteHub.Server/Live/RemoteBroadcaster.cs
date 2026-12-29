using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using RemoteHub.Contracts;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Server.Live;

/// <summary>
/// Schickt Tastendrücke der Fernbedienungen und Änderungen der Liste (angesteckt, abgezogen, übernommen) an alle
/// Oberflächen. Tastendrücke gehen der Reihe nach einzeln raus, Listenänderungen werden zusammengefasst.
/// </summary>
public sealed class RemoteBroadcaster(
    RemoteService remotes,
    ButtonDispatcher dispatcher,
    IHubContext<LiveHub> hub,
    ILogger<RemoteBroadcaster> logger) : BackgroundService
{
    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(100);
    private readonly Channel<RemoteButtonEvent?> _messages = Channel.CreateBounded<RemoteButtonEvent?>(
        new BoundedChannelOptions(100) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private volatile bool _listChanged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        remotes.RemotesChanged += OnRemotesChanged;
        dispatcher.ButtonPressed += OnButtonPressed;
        try
        {
            await foreach (var message in _messages.Reader.ReadAllAsync(stoppingToken))
            {
                if (message is not null)
                {
                    await SendAsync(LiveHubMethods.RemoteButton, message, stoppingToken);
                }
                else if (_listChanged)
                {
                    await Task.Delay(Coalesce, stoppingToken);
                    _listChanged = false;
                    await SendAsync(LiveHubMethods.RemotesChanged, null, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            remotes.RemotesChanged -= OnRemotesChanged;
            dispatcher.ButtonPressed -= OnButtonPressed;
        }
    }

    private void OnRemotesChanged()
    {
        _listChanged = true;
        _messages.Writer.TryWrite(null);
    }

    private void OnButtonPressed(RemoteButtonEvent e) => _messages.Writer.TryWrite(e);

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
