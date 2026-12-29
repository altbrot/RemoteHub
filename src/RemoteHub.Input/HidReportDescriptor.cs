namespace RemoteHub.Input;

/// <summary>
/// Wertet den Report-Deskriptor eines HID-Geräts aus (<c>report_descriptor</c> im Sysfs), so weit es für das echte
/// Loslassen der System-Tasten (Power, Sleep, Wake) nötig ist.
/// </summary>
/// <remarks>
/// Viele Fernbedienungen beschreiben diese Tasten als „relativ“. Der Kernel meldet sie dann sofort nach dem Drücken als
/// losgelassen (<c>hidinput_hid_event</c> in <c>hid-input.c</c>), ein langer Druck ist über evdev nicht zu erkennen.
/// In den Rohdaten (<c>/dev/hidrawN</c>) steht das echte Loslassen: ein Bericht nur aus Nullen. Am Rii i25 gemessen:
/// Drücken <c>02 02 00</c>, Loslassen <c>03 00 00</c>, also mit anderer Berichtsnummer. Deshalb zählt jeder leere
/// Bericht der Schnittstelle, nur nicht der einer Maus (der kommt auch während des Haltens).
/// </remarks>
internal sealed class HidReportDescriptor
{
    private const uint Pointer = 0x10001;
    private const uint Mouse = 0x10002;
    // System Control: Generic Desktop 0x80–0xBF (hid-input.c, hidinput_configure_usage)
    private const uint SystemControlFirst = 0x10080;
    private const uint SystemControlLast = 0x100bf;

    private readonly HashSet<uint> _autoReleased = [];
    private readonly HashSet<byte> _mouseReports = [];
    private bool _numbered;

    private HidReportDescriptor()
    {
    }

    /// <summary>
    /// Tasten, die der Kernel sofort wieder loslässt, als HID-Usage wie in MSC_SCAN (Sleep = 0x10082). Nur System-Tasten:
    /// Bei anderen relativen Tasten (Drehregler für die Lautstärke) ist nicht sicher, dass ein leerer Bericht folgt.
    /// </summary>
    public IReadOnlySet<uint> AutoReleased => _autoReleased;

    /// <summary>Was ein Bericht aus <c>/dev/hidrawN</c> über gehaltene Tasten sagt: losgelassen, gedrückt oder nichts (Maus).</summary>
    public bool? IsRelease(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty || _mouseReports.Contains(_numbered ? report[0] : (byte)0))
        {
            return null;
        }
        return !(_numbered ? report[1..] : report).ContainsAnyExcept((byte)0);
    }

    /// <summary>Unvollständige oder fehlerhafte Deskriptoren werden bis zum Fehler ausgewertet.</summary>
    public static HidReportDescriptor Parse(ReadOnlySpan<byte> data)
    {
        var result = new HidReportDescriptor();
        var global = new Global(0, 0);
        var globals = new Stack<Global>();
        var applications = new Stack<uint>();
        var usages = new List<(uint First, uint Last)>();
        uint usageMinimum = 0;

        while (!data.IsEmpty)
        {
            var prefix = data[0];
            if (prefix == 0xfe)
            {
                // Langes Element (in der Praxis unbenutzt): Länge, Kennung, Daten
                if (data.Length < 3 || data.Length < 3 + data[1])
                {
                    break;
                }
                data = data[(3 + data[1])..];
                continue;
            }
            var size = (prefix & 3) == 3 ? 4 : prefix & 3;
            if (data.Length < 1 + size)
            {
                break;
            }
            uint value = 0;
            for (var i = 0; i < size; i++)
            {
                value |= (uint)data[1 + i] << (8 * i);
            }
            data = data[(1 + size)..];

            // Vier Byte lange Usages enthalten die Seite schon
            uint Usage() => size == 4 ? value : (global.Page << 16) | value;

            switch (prefix & 0xfc)
            {
                case 0x04: // Usage Page
                    global = global with { Page = value };
                    break;
                case 0x84: // Report ID
                    global = global with { ReportId = (byte)value };
                    result._numbered = true;
                    break;
                case 0xa4: // Push
                    globals.Push(global);
                    break;
                case 0xb4: // Pop
                    globals.TryPop(out global);
                    break;
                case 0x08: // Usage
                    usages.Add((Usage(), Usage()));
                    break;
                case 0x18: // Usage Minimum
                    usageMinimum = Usage();
                    break;
                case 0x28: // Usage Maximum
                    usages.Add((usageMinimum, Usage()));
                    break;
                case 0xa0: // Collection: nur die Art „Application“ zählt, innere erben sie
                    applications.Push(value == 1 && usages.Count > 0 ? usages[^1].Last : applications.TryPeek(out var outer) ? outer : 0);
                    usages.Clear();
                    break;
                case 0xc0: // End Collection
                    applications.TryPop(out _);
                    usages.Clear();
                    break;
                case 0x80: // Input
                    result.AddInput(global.ReportId, applications.TryPeek(out var application) ? application : 0, value, usages);
                    usages.Clear();
                    break;
                case 0x90: // Output
                case 0xb0: // Feature
                    usages.Clear();
                    break;
            }
        }
        return result;
    }

    private void AddInput(byte reportId, uint application, uint flags, List<(uint First, uint Last)> usages)
    {
        const uint constant = 0x1;
        const uint relative = 0x4;
        if (application is Mouse or Pointer)
        {
            _mouseReports.Add(reportId);
            return;
        }
        if ((flags & constant) != 0 || (flags & relative) == 0)
        {
            return;
        }
        foreach (var (first, last) in usages)
        {
            for (var usage = Math.Max(first, SystemControlFirst); usage <= Math.Min(last, SystemControlLast); usage++)
            {
                _autoReleased.Add(usage);
            }
        }
    }

    private readonly record struct Global(uint Page, byte ReportId);
}
