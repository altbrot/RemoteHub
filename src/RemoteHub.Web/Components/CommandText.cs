using RemoteHub.Contracts;

namespace RemoteHub.Web.Components;

public static class CommandText
{
    /// <summary>
    /// Beschriftung eines Gerätebefehls. Kennt das Gerät ihn nicht mehr (z. B. Buchstabe der Bluetooth-Tastatur geändert),
    /// steht das dabei; ohne Befehlsliste (Gerät läuft nicht) nur die Kennung.
    /// </summary>
    public static string Label(IReadOnlyList<DeviceCommand> commands, string? command) =>
        command is null ? ""
        : commands.FirstOrDefault(c => c.Id == command)?.Label
            ?? (commands.Count > 0 ? $"{command} (gibt es nicht mehr)" : command);
}
