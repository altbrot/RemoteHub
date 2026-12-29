using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Server.Live;

/// <summary>
/// Schickt Geräteänderungen an alle Oberflächen. Änderungen, die kurz hintereinander kommen
/// (z. B. Lautstärke am Drehregler), werden pro Gerät zusammengefasst.
/// </summary>
public sealed class DeviceBroadcaster(
    DeviceManager manager,
    DeviceService devices,
    IHubContext<LiveHub> hub,
    ILogger<DeviceBroadcaster> logger) : BackgroundService
{
    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(50);
    private readonly Channel<int> _changes = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        manager.DeviceChanged += OnDeviceChanged;
        try
        {
            var pending = new HashSet<int>();
            while (await _changes.Reader.WaitToReadAsync(stoppingToken))
            {
                await Task.Delay(Coalesce, stoppingToken);
                while (_changes.Reader.TryRead(out var id))
                {
                    pending.Add(id);
                }
                foreach (var id in pending)
                {
                    await SendAsync(id, stoppingToken);
                }
                pending.Clear();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            manager.DeviceChanged -= OnDeviceChanged;
        }
    }

    private void OnDeviceChanged(int id) => _changes.Writer.TryWrite(id);

    private async Task SendAsync(int id, CancellationToken ct)
    {
        try
        {
            if (devices.Find(id) is { } info)
            {
                await hub.Clients.All.SendAsync(LiveHubMethods.DeviceChanged, info, ct);
            }
            else
            {
                await hub.Clients.All.SendAsync(LiveHubMethods.DeviceRemoved, id, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Änderung an Gerät {Id} konnte nicht verschickt werden", id);
        }
    }
}
