using System.Security;

namespace RemoteHub.Bluetooth;

/// <summary>
/// Bluetooth-HID-Protokoll (HIDP) der Geräteseite: Antworten auf Anfragen des Hosts im Steuerkanal (PSM 17),
/// Eingabe-Reports für den Interrupt-Kanal (PSM 19) und der SDP-Eintrag. Ohne Ein-/Ausgabe, damit testbar.
/// </summary>
public static class HidProtocol
{
    public const ushort ControlPsm = 0x11;
    public const ushort InterruptPsm = 0x13;
    public const string HidUuid = "00001124-0000-1000-8000-00805f9b34fb";

    public const byte KeyboardReportId = 1;
    public const byte ConsumerReportId = 2;

    // Kopf eines HIDP-Pakets: Typ in den oberen 4 Bit, Parameter in den unteren
    private const byte Handshake = 0x00;
    private const byte HidControl = 0x10;
    private const byte GetReport = 0x40;
    private const byte SetReport = 0x50;
    private const byte GetProtocol = 0x60;
    private const byte SetProtocol = 0x70;
    private const byte GetIdle = 0x80;
    private const byte SetIdle = 0x90;
    private const byte Data = 0xA0;

    private const byte ReportTypeInput = 1;
    private const byte ReportTypeOutput = 2;

    private const byte HandshakeSuccessful = 0x0;
    private const byte HandshakeInvalidReportId = 0x2;
    private const byte HandshakeUnsupported = 0x3;

    /// <summary>HID_CONTROL mit „Virtual Cable Unplug“: Host oder Gerät heben die Kopplung auf.</summary>
    public static ReadOnlySpan<byte> VirtualCableUnplug => [HidControl | 0x05];

    /// <summary>
    /// Report-Deskriptor: Report 1 = Tastatur (Modifikatoren, reserviert, 6 Tasten; Ausgabe: LEDs),
    /// Report 2 = Consumer Control (eine 16-Bit-Usage, Medientasten).
    /// </summary>
    public static ReadOnlySpan<byte> ReportDescriptor =>
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01,
        0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
        0x95, 0x01, 0x75, 0x08, 0x81, 0x01,
        0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x91, 0x02,
        0x95, 0x01, 0x75, 0x03, 0x91, 0x01,
        0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00,
        0xC0,
        0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x02,
        0x15, 0x00, 0x26, 0xFF, 0x03, 0x19, 0x00, 0x2A, 0xFF, 0x03, 0x75, 0x10, 0x95, 0x01, 0x81, 0x00,
        0xC0,
    ];

    /// <summary>Was der Host über den Steuerkanal verlangt hat.</summary>
    public enum ControlAction
    {
        None,

        /// <summary>Der Host hebt die Kopplung auf (Virtual Cable Unplug): Verbindung trennen, Kopplung löschen.</summary>
        Unplug,
    }

    /// <summary>
    /// Beantwortet eine Nachricht des Hosts im Steuerkanal. <paramref name="reply"/> ist null, wenn keine Antwort
    /// nötig ist. Merkt sich Protokollmodus (Boot/Report), LED-Zustand und Idle-Rate in <paramref name="state"/>.
    /// </summary>
    public static ControlAction HandleControl(ReadOnlySpan<byte> message, HidState state, out byte[]? reply)
    {
        reply = null;
        if (message.Length == 0)
        {
            return ControlAction.None;
        }
        var type = (byte)(message[0] & 0xF0);
        var parameter = (byte)(message[0] & 0x0F);
        switch (type)
        {
            case HidControl:
                return parameter == 0x05 ? ControlAction.Unplug : ControlAction.None;

            case GetReport:
                reply = GetReportReply(parameter, message[1..], state);
                return ControlAction.None;

            case SetReport:
                if ((parameter & 0x03) == ReportTypeOutput && message.Length >= 3 && message[1] == KeyboardReportId)
                {
                    state.Leds = message[2];
                }
                else if ((parameter & 0x03) == ReportTypeOutput && message.Length == 2)
                {
                    state.Leds = message[1]; // Boot-Protokoll: ohne Report-ID
                }
                reply = [Handshake | HandshakeSuccessful];
                return ControlAction.None;

            case GetProtocol:
                reply = [Data, state.BootProtocol ? (byte)0 : (byte)1];
                return ControlAction.None;

            case SetProtocol:
                state.BootProtocol = (parameter & 0x01) == 0;
                reply = [Handshake | HandshakeSuccessful];
                return ControlAction.None;

            case GetIdle:
                reply = [Data, state.IdleRate];
                return ControlAction.None;

            case SetIdle:
                if (message.Length >= 2)
                {
                    state.IdleRate = message[1];
                }
                reply = [Handshake | HandshakeSuccessful];
                return ControlAction.None;

            case Data:
                return ControlAction.None;

            default:
                reply = [Handshake | HandshakeUnsupported];
                return ControlAction.None;
        }
    }

    private static byte[] GetReportReply(byte parameter, ReadOnlySpan<byte> payload, HidState state)
    {
        var reportType = (byte)(parameter & 0x03);
        if (state.BootProtocol)
        {
            return reportType switch
            {
                ReportTypeInput => [Data | ReportTypeInput, .. new byte[8]],
                ReportTypeOutput => [Data | ReportTypeOutput, state.Leds],
                _ => [Handshake | HandshakeUnsupported],
            };
        }
        if (payload.Length == 0)
        {
            return [Handshake | HandshakeInvalidReportId];
        }
        return (reportType, payload[0]) switch
        {
            (ReportTypeInput, KeyboardReportId) => [Data | ReportTypeInput, KeyboardReportId, .. new byte[8]],
            (ReportTypeInput, ConsumerReportId) => [Data | ReportTypeInput, ConsumerReportId, 0, 0],
            (ReportTypeOutput, KeyboardReportId) => [Data | ReportTypeOutput, KeyboardReportId, state.Leds],
            _ => [Handshake | HandshakeInvalidReportId],
        };
    }

    /// <summary>
    /// Paket für den Interrupt-Kanal: Taste gedrückt (<paramref name="pressed"/>) oder losgelassen. Im Boot-Protokoll
    /// gibt es nur die Tastatur ohne Report-ID; Medientasten liefern dann null.
    /// </summary>
    public static byte[]? InputReport(HidKey key, bool pressed, bool bootProtocol)
    {
        if (key.Consumer)
        {
            if (bootProtocol)
            {
                return null;
            }
            return pressed
                ? [Data | ReportTypeInput, ConsumerReportId, (byte)(key.Usage & 0xFF), (byte)(key.Usage >> 8)]
                : [Data | ReportTypeInput, ConsumerReportId, 0, 0];
        }
        byte[] keyboard = pressed ? [key.Modifiers, 0, (byte)key.Usage, 0, 0, 0, 0, 0] : new byte[8];
        return bootProtocol
            ? [Data | ReportTypeInput, .. keyboard]
            : [Data | ReportTypeInput, KeyboardReportId, .. keyboard];
    }

    /// <summary>
    /// SDP-Eintrag als BlueZ-XML (ProfileManager1.RegisterProfile, Option „ServiceRecord“): HID-Tastatur mit
    /// Steuer- und Interrupt-Kanal, Report-Deskriptor, „Virtual Cable“ und Wiederverbinden durch das Gerät.
    /// </summary>
    public static string ServiceRecord(string name)
    {
        var escaped = SecurityElement.Escape(name);
        var descriptor = Convert.ToHexString(ReportDescriptor).ToLowerInvariant();
        return $"""
            <?xml version="1.0" encoding="UTF-8" ?>
            <record>
              <attribute id="0x0001"><sequence><uuid value="0x1124" /></sequence></attribute>
              <attribute id="0x0004">
                <sequence>
                  <sequence><uuid value="0x0100" /><uint16 value="0x0011" /></sequence>
                  <sequence><uuid value="0x0011" /></sequence>
                </sequence>
              </attribute>
              <attribute id="0x0005"><sequence><uuid value="0x1002" /></sequence></attribute>
              <attribute id="0x0006"><sequence><uint16 value="0x656e" /><uint16 value="0x006a" /><uint16 value="0x0100" /></sequence></attribute>
              <attribute id="0x0009"><sequence><sequence><uuid value="0x1124" /><uint16 value="0x0101" /></sequence></sequence></attribute>
              <attribute id="0x000d">
                <sequence>
                  <sequence>
                    <sequence><uuid value="0x0100" /><uint16 value="0x0013" /></sequence>
                    <sequence><uuid value="0x0011" /></sequence>
                  </sequence>
                </sequence>
              </attribute>
              <attribute id="0x0100"><text value="{escaped}" /></attribute>
              <attribute id="0x0101"><text value="Tastatur" /></attribute>
              <attribute id="0x0102"><text value="RemoteHub" /></attribute>
              <attribute id="0x0201"><uint16 value="0x0111" /></attribute>
              <attribute id="0x0202"><uint8 value="0x40" /></attribute>
              <attribute id="0x0203"><uint8 value="0x00" /></attribute>
              <attribute id="0x0204"><boolean value="true" /></attribute>
              <attribute id="0x0205"><boolean value="true" /></attribute>
              <attribute id="0x0206"><sequence><sequence><uint8 value="0x22" /><text encoding="hex" value="{descriptor}" /></sequence></sequence></attribute>
              <attribute id="0x0207"><sequence><sequence><uint16 value="0x0409" /><uint16 value="0x0100" /></sequence></sequence></attribute>
              <attribute id="0x0209"><boolean value="true" /></attribute>
              <attribute id="0x020a"><boolean value="true" /></attribute>
              <attribute id="0x020b"><uint16 value="0x0100" /></attribute>
              <attribute id="0x020c"><uint16 value="0x0c80" /></attribute>
              <attribute id="0x020d"><boolean value="false" /></attribute>
              <attribute id="0x020e"><boolean value="true" /></attribute>
            </record>
            """;
    }
}

/// <summary>Zustand, den der Host über den Steuerkanal setzt.</summary>
public sealed class HidState
{
    /// <summary>Boot-Protokoll (vereinfachte Tastatur ohne Report-IDs) statt Report-Protokoll.</summary>
    public bool BootProtocol { get; set; }

    /// <summary>LEDs der Tastatur (Num, Caps, Scroll …), vom Host gesetzt.</summary>
    public byte Leds { get; set; }

    public byte IdleRate { get; set; }
}
