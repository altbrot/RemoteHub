using RemoteHub.Contracts;

namespace RemoteHub.Core.Panel;

/// <summary>Was von LED und Taster vorhanden ist; <paramref name="Description"/> nennt die Pins oder den Grund, warum sie fehlen.</summary>
public sealed record PanelHardwareStatus(bool Led, bool Button, string Description)
{
    public static PanelHardwareStatus None(string reason) => new(false, false, reason);
}

/// <summary>Status-LED und Taster (auf dem Pi über GPIO, <c>RemoteHub.Gpio</c>).</summary>
public interface IPanelHardware
{
    /// <summary>
    /// Öffnet LED und Taster. Fehlt etwas, bleibt der Rest nutzbar. <paramref name="buttonChanged"/> kommt aus einem
    /// eigenen Thread: true = gedrückt, false = losgelassen.
    /// </summary>
    PanelHardwareStatus Open(PanelOptions options, Action<bool> buttonChanged);

    /// <summary>Ohne geöffnete LED ohne Wirkung.</summary>
    void SetLed(LedColor color);

    void Close();
}

/// <summary>Ohne Hardware (Tests, Entwicklung): Die LED-Logik läuft trotzdem, die Diagnose zeigt ihren Zustand.</summary>
internal sealed class NoPanelHardware : IPanelHardware
{
    public PanelHardwareStatus Open(PanelOptions options, Action<bool> buttonChanged) => PanelHardwareStatus.None("keine GPIO-Anbindung");

    public void SetLed(LedColor color)
    {
    }

    public void Close()
    {
    }
}
