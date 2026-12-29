using System.Diagnostics;

namespace RemoteHub.Server.Diagnostics;

/// <summary>Misst die Zeit vom Prozessstart bis Kestrel Anfragen annimmt.</summary>
public sealed class StartupClock
{
    public double? StartupMilliseconds { get; private set; }

    public void MarkStarted()
    {
        using var process = Process.GetCurrentProcess();
        StartupMilliseconds = (DateTime.Now - process.StartTime).TotalMilliseconds;
    }
}
