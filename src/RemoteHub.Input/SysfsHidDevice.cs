namespace RemoteHub.Input;

/// <summary>
/// Das HID-Gerät hinter einem Eingabegerät: <c>/sys/class/input/eventN/device</c> ist das Eingabegerät, dessen
/// <c>device</c> das HID-Gerät. Mehrere Eingabegeräte (Maus, System Control, Consumer Control) können dasselbe haben.
/// </summary>
internal static class SysfsHidDevice
{
    /// <summary>Report-Deskriptor; <c>null</c>, wenn das Eingabegerät kein HID-Gerät ist.</summary>
    public static HidReportDescriptor? ReadDescriptor(string sysRoot, string node)
    {
        try
        {
            // Nicht File.ReadAllBytes: Sysfs meldet 4096 Byte, liefert aber weniger, das gilt dort als Fehler
            using var file = File.OpenRead(Path.Combine(HidDirectory(sysRoot, node), "report_descriptor"));
            using var data = new MemoryStream();
            file.CopyTo(data);
            return HidReportDescriptor.Parse(data.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Name der Gerätedatei für die Rohdaten, z. B. „hidraw1“. Der Kernel legt sie kurz nach dem Eingabegerät an.</summary>
    public static string? FindHidRaw(string sysRoot, string node)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(Path.Combine(HidDirectory(sysRoot, node), "hidraw"), "hidraw*")
                .Select(Path.GetFileName)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string HidDirectory(string sysRoot, string node) =>
        Path.Combine(sysRoot, Path.GetFileName(node), "device", "device");
}
