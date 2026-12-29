using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using RemoteHub.Contracts;
using RemoteHub.Core.Panel;
using RemoteHub.Server.Live;

namespace RemoteHub.Server.Diagnostics;

public sealed class DiagnosticsCollector(StartupClock startupClock, LiveClientCounter liveClients, StatusLight statusLight)
{
    private static readonly string Version =
        typeof(DiagnosticsCollector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unbekannt";

    public DiagnosticsInfo Collect()
    {
        using var process = Process.GetCurrentProcess();
        var gcInfo = GC.GetGCMemoryInfo();

        return new DiagnosticsInfo(
            Version,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.RuntimeIdentifier,
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.ProcessorCount,
            startupClock.StartupMilliseconds,
            DateTime.Now - process.StartTime,
            process.WorkingSet64,
            process.PrivateMemorySize64,
            GC.GetTotalMemory(forceFullCollection: false),
            gcInfo.TotalCommittedBytes,
            GCSettings.IsServerGC,
            GCSettings.LatencyMode != GCLatencyMode.Batch,
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            liveClients.Count,
            statusLight.Info);
    }
}
