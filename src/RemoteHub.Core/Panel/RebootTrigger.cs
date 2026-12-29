using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RemoteHub.Core.Panel;

/// <summary>
/// Fordert einen Neustart des Pi an, indem es <see cref="PanelOptions.RebootTrigger"/> anlegt. Die systemd-Unit
/// <c>remotehub-reboot.path</c> sieht die Datei und startet neu. So braucht der Dienst keine Rechte dafür
/// (er läuft mit <c>NoNewPrivileges</c>, und Armbian Minimal hat nicht unbedingt polkit).
/// </summary>
public sealed class RebootTrigger(IOptions<PanelOptions> options, ILogger<RebootTrigger> logger)
{
    public bool Request()
    {
        var path = options.Value.RebootTrigger;
        try
        {
            File.WriteAllText(path, DateTimeOffset.Now.ToString("O"));
            logger.LogWarning("Neustart des Pi angefordert ({Path})", path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Neustart nicht möglich: {Path} lässt sich nicht anlegen ({Message}). Läuft der Hub als Dienst (install.sh)?",
                path, ex.Message);
            return false;
        }
    }
}
