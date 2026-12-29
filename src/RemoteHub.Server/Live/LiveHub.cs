using Microsoft.AspNetCore.SignalR;

namespace RemoteHub.Server.Live;

/// <summary>Live-Verbindung zur Oberfläche: Ticks, Geräteänderungen und Szenen, später Tastendrücke.</summary>
public sealed class LiveHub(LiveClientCounter clients) : Hub
{
    public override Task OnConnectedAsync()
    {
        clients.Increment();
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        clients.Decrement();
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed class LiveClientCounter
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Increment() => Interlocked.Increment(ref _count);

    public void Decrement() => Interlocked.Decrement(ref _count);
}
