namespace RemoteHub.Core.Panel;

/// <summary>Status-LED und Taster am Gehäuse, Abschnitt <c>RemoteHub:Panel</c> der Konfiguration.</summary>
public sealed class PanelOptions
{
    public const string Section = "RemoteHub:Panel";

    /// <summary>LED und Taster verwenden. Ohne GPIOs (Windows, WSL) bleibt es ohnehin ohne Wirkung.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Pins der LED und des Tasters (Trägerplatine, <c>hardware/konzept.md</c>). Schreibweise wie im Allwinner-Datenblatt
    /// (<c>PG6</c>), als Name der Leitung, wie ihn der Kernel meldet, oder als Chip und Nummer (<c>gpiochip0:198</c>).
    /// </summary>
    public string LedRed { get; set; } = "PG6";

    public string LedGreen { get; set; } = "PG7";

    public string LedBlue { get; set; } = "PG8";

    /// <summary>
    /// Anteil von Grün in Mischfarben (gelb, weiß), 0 bis 1: Grün leuchtet bei der RGB-LED der Trägerplatine etwa
    /// 3,5-mal so hell wie Rot und Blau (500 statt 120 mcd), ungetaktet sähe Gelb grün aus. 1 schaltet das Takten ab.
    /// </summary>
    public double GreenInMix { get; set; } = 0.25;

    /// <summary>Taster gegen GND; der Pin bekommt zusätzlich den internen Pull-up.</summary>
    public string Button { get; set; } = "PG9";

    /// <summary>Kürzer gedrückt gilt als kurzer Druck (Bluetooth-Tastatur koppeln).</summary>
    public TimeSpan ShortPress { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// So lange halten, damit Loslassen den Pi neu startet (die LED wird dann gelb). Dazwischen bewirkt Loslassen nichts.
    /// </summary>
    public TimeSpan LongPress { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>So lange muss das Netzwerk fehlen, bevor die LED rot leuchtet (kurze WLAN-Aussetzer und der Start bleiben still).</summary>
    public TimeSpan NoNetworkDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Abstand der Netzwerkprüfung zusätzlich zu den Meldungen des Systems.</summary>
    public TimeSpan NetworkCheckInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Diese Datei anlegen startet den Pi neu: Die systemd-Unit <c>remotehub-reboot.path</c> wartet darauf
    /// (<c>scripts/pi/system</c>). Der Dienst selbst darf nicht neu starten.
    /// </summary>
    public string RebootTrigger { get; set; } = "/run/remotehub/reboot";

    /// <summary>Gerätetyp, den ein kurzer Druck koppelt (das erste Gerät dieses Typs).</summary>
    public string PairingDriver { get; set; } = "btkeyboard";
}
