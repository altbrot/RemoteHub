using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Live;

/// <summary>Schickt alle zwei Sekunden einen Tick an die Oberflächen, solange welche verbunden sind.</summary>
public sealed class LiveTickService(IHubContext<LiveHub> hub, LiveClientCounter clients) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (clients.Count == 0)
            {
                continue;
            }

            using var process = Process.GetCurrentProcess();
            var tick = new LiveTick(DateTimeOffset.Now, process.WorkingSet64, clients.Count);
            await hub.Clients.All.SendAsync(LiveHubMethods.Tick, tick, stoppingToken);
        }
    }
}
