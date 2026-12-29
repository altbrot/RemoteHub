using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteHub.Core.Remotes;
using RemoteHub.Input;

namespace RemoteHub.Drivers.Tests.Input;

/// <summary>
/// evdev ohne echte Hardware: nachgebildetes Sysfs in einem Temp-Verzeichnis, als Gerätedatei eine Pipe (FIFO).
/// Exklusiv belegen geht mit einer Pipe nicht (ENOTTY), das erscheint als Fehler; gelesen wird trotzdem.
/// </summary>
public sealed class EvdevTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "remotehub-evdev", Guid.NewGuid().ToString("N"));
    private string Sys => Path.Combine(_root, "sys");
    private string Dev => Path.Combine(_root, "dev");

    public EvdevTests()
    {
        Directory.CreateDirectory(Sys);
        Directory.CreateDirectory(Dev);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Wie <c>/sys/class/input/eventN/device/…</c>; Name mit zwei Leerzeichen vorn wie beim Rii-Dongle.</summary>
    private void SysfsDevice(int number, string name, string bus, string vendor, string product, string phys, string ev = "120013")
    {
        var device = Path.Combine(Sys, $"event{number}", "device");
        Directory.CreateDirectory(Path.Combine(device, "id"));
        Directory.CreateDirectory(Path.Combine(device, "capabilities"));
        File.WriteAllText(Path.Combine(device, "name"), $"  {name}\n");
        File.WriteAllText(Path.Combine(device, "phys"), phys + "\n");
        File.WriteAllText(Path.Combine(device, "uniq"), "\n");
        File.WriteAllText(Path.Combine(device, "id", "bustype"), bus + "\n");
        File.WriteAllText(Path.Combine(device, "id", "vendor"), vendor + "\n");
        File.WriteAllText(Path.Combine(device, "id", "product"), product + "\n");
        File.WriteAllText(Path.Combine(device, "capabilities", "ev"), ev + "\n");
    }

    private string Fifo(int number) => Fifo($"event{number}");

    private string Fifo(string name)
    {
        var path = Path.Combine(Dev, name);
        using var mkfifo = Process.Start("mkfifo", path);
        mkfifo.WaitForExit();
        Assert.Equal(0, mkfifo.ExitCode);
        return path;
    }

    private static byte[] Event(ushort type, ushort code, int value, int wordSize = 0)
    {
        wordSize = wordSize == 0 ? IntPtr.Size : wordSize;
        var buffer = new byte[2 * wordSize + 8];
        // Zeitstempel: beliebig, wird nicht ausgewertet
        buffer[0] = 0x42;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(2 * wordSize), type);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(2 * wordSize + 2), code);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(2 * wordSize + 4), value);
        return buffer;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < 5000, message);
            await Task.Delay(10);
        }
    }

    [Theory]
    [InlineData(4)] // armhf: Zeitstempel aus zwei 32-Bit-Wörtern, 16 Byte
    [InlineData(8)] // x64: 24 Byte
    public void Ereignisse_zerlegen(int wordSize)
    {
        byte[] data = [.. Event(4, 4, 0xc00e9, wordSize), .. Event(1, 115, 1, wordSize), .. Event(0, 0, 0, wordSize), 1, 2, 3];
        var events = new List<RawInputEvent>();

        InputEventParser.Parse(data, wordSize, events);

        Assert.Equal([new RawInputEvent(4, 4, 0xc00e9), new RawInputEvent(1, 115, 1), new RawInputEvent(0, 0, 0)], events);
    }

    [Fact]
    public void Sysfs_lesen()
    {
        SysfsDevice(0, "sunxi-ir", "0019", "0001", "0001", "sunxi-ir/input0");
        SysfsDevice(10, "AirMouse Consumer Control", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input1");
        SysfsDevice(2, "AirMouse", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input0");
        // Nur relative Bewegung, keine Tasten
        SysfsDevice(3, "Sensor", "0003", "046d", "c077", "usb-x/input0", ev: "5");
        Directory.CreateDirectory(Path.Combine(Sys, "input3"));
        Directory.CreateDirectory(Path.Combine(Sys, "mice"));

        var devices = SysfsInputScanner.Scan(Sys, "/dev/input");

        Assert.Equal(["/dev/input/event0", "/dev/input/event2", "/dev/input/event3", "/dev/input/event10"], devices.Select(d => d.Node));
        Assert.Equal(new InputDeviceInfo("/dev/input/event2", "AirMouse", 0x03, 0x1997, 0x2433, "usb-1c1b000.usb-1.4/input0", "", true), devices[1]);
        Assert.False(devices[2].HasKeys);
        Assert.Empty(SysfsInputScanner.Scan(Path.Combine(_root, "fehlt"), "/dev/input"));
    }

    [Fact]
    public async Task Aktive_Fernbedienung_lesen()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Nur unter Linux");
        SysfsDevice(5, "AirMouse Consumer Control", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input1");
        SysfsDevice(6, "Andere Tastatur", "0003", "046d", "c31c", "usb-1c1b000.usb-1.3/input0");
        var fifo = Fifo(5);
        Fifo(6);
        var buttons = new ConcurrentQueue<InputButtonEvent>();
        using var source = new EvdevInputSource(Sys, Dev, Dev, TimeSpan.FromMilliseconds(100), NullLogger.Instance);
        source.Button += buttons.Enqueue;

        source.Start();
        await WaitUntilAsync(() => source.Devices.Count == 2, "Geräte nicht gefunden");
        source.SetActive(new HashSet<string> { "usb:1997:2433" });
        // Geöffnet: eine Pipe lässt sich nicht exklusiv belegen
        await WaitUntilAsync(() => source.Errors.ContainsKey("usb:1997:2433"), "Gerät nicht geöffnet");
        Assert.Contains("nicht exklusiv belegbar", source.Errors["usb:1997:2433"]);
        Assert.DoesNotContain("usb:046d:c31c", source.Errors.Keys);

        await using (var writer = new FileStream(fifo, FileMode.Open, FileAccess.Write))
        {
            byte[] press = [.. Event(4, 4, 0xc00e9), .. Event(1, 115, 1), .. Event(0, 0, 0)];
            byte[] release = [.. Event(1, 115, 0), .. Event(0, 0, 0)];
            await writer.WriteAsync(press, TestContext.Current.CancellationToken);
            await writer.FlushAsync(TestContext.Current.CancellationToken);
            await writer.WriteAsync(release, TestContext.Current.CancellationToken);
            await writer.FlushAsync(TestContext.Current.CancellationToken);
            await WaitUntilAsync(() => buttons.Count == 2, "Tasten nicht gelesen");
        }

        Assert.Equal(
            [new InputButtonEvent("usb:1997:2433", fifo, 115, 0xc00e9, 1), new InputButtonEvent("usb:1997:2433", fifo, 115, null, 0)],
            buttons);
        Assert.Equal("KEY_VOLUMEUP", buttons.First().Button);

        source.SetActive(new HashSet<string>());
        await WaitUntilAsync(() => source.Errors.Count == 0, "Nicht freigegeben");
        source.Stop();
    }

    /// <summary>HID-Gerät hinter dem Eingabegerät: <c>eventN/device/device/…</c></summary>
    private void HidDevice(int number, string hidRaw)
    {
        var hid = Path.Combine(Sys, $"event{number}", "device", "device");
        Directory.CreateDirectory(Path.Combine(hid, "hidraw", hidRaw));
        File.WriteAllBytes(Path.Combine(hid, "report_descriptor"), HidReportDescriptorTests.Dongle);
    }

    private static readonly byte[] SleepPress = [.. Event(4, 4, 0x10082), .. Event(1, 142, 1), .. Event(0, 0, 0)];
    // Vom Kernel sofort danach, ohne MSC_SCAN
    private static readonly byte[] SleepKernelRelease = [.. Event(1, 142, 0), .. Event(0, 0, 0)];

    private static async Task SendAsync(FileStream device, byte[] data)
    {
        await device.WriteAsync(data, TestContext.Current.CancellationToken);
        await device.FlushAsync(TestContext.Current.CancellationToken);
        // Eine Pipe trennt die Berichte nicht, jeder muss einzeln gelesen werden
        await Task.Delay(50, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task System_Taste_wird_erst_mit_dem_leeren_Bericht_losgelassen()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Nur unter Linux");
        SysfsDevice(8, "AirMouse System Control", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input1");
        HidDevice(8, "hidraw1");
        var buttons = new ConcurrentQueue<InputButtonEvent>();
        // Lesen und schreiben: öffnet ohne Gegenstelle, und die Quelle sieht kein Ende der Datei
        await using var keys = new FileStream(Fifo(8), FileMode.Open, FileAccess.ReadWrite);
        await using var raw = new FileStream(Fifo("hidraw1"), FileMode.Open, FileAccess.ReadWrite);
        using var source = new EvdevInputSource(Sys, Dev, Dev, TimeSpan.FromMilliseconds(100), NullLogger.Instance);
        source.Button += buttons.Enqueue;
        source.Start();
        source.SetActive(new HashSet<string> { "usb:1997:2433" });
        await WaitUntilAsync(() => source.Errors.ContainsKey("usb:1997:2433"), "Gerät nicht geöffnet");

        // Ablauf wie am Rii i25 gemessen, zweimal, dazwischen bewegt sich die Maus
        for (var press = 1; press <= 2; press++)
        {
            await SendAsync(raw, [0x02, 0x02, 0x00]);
            await SendAsync(keys, [.. SleepPress, .. SleepKernelRelease]);
            await SendAsync(raw, [0x01, 0x00, 0x05, 0xfb, 0x00]);
            await SendAsync(raw, [0x01, 0x00, 0x00, 0x00, 0x00]);
            Assert.Equal(2 * press - 1, buttons.Count);
            Assert.Equal(InputButtonEvent.Pressed, buttons.Last().Value);

            await SendAsync(raw, [0x03, 0x00, 0x00]);
            await WaitUntilAsync(() => buttons.Count == 2 * press, "Loslassen fehlt");
            Assert.Equal(("KEY_SLEEP", InputButtonEvent.Released), (buttons.Last().Button, buttons.Last().Value));
        }

        // Ohne gehaltene Taste löst ein leerer Bericht nichts aus
        await SendAsync(raw, [0x03, 0x00, 0x00]);
        Assert.Equal(4, buttons.Count);
        source.Stop();
    }

    [Fact]
    public async Task Ohne_Zugriff_auf_die_Rohdaten_gilt_das_Loslassen_des_Kernels()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.UserName != "root", "Nur unter Linux ohne root");
        SysfsDevice(9, "AirMouse System Control", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input1");
        HidDevice(9, "hidraw1");
        var hidRaw = Fifo("hidraw1");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(hidRaw, UnixFileMode.None);
        }
        var buttons = new ConcurrentQueue<InputButtonEvent>();
        await using var keys = new FileStream(Fifo(9), FileMode.Open, FileAccess.ReadWrite);
        using var source = new EvdevInputSource(Sys, Dev, Dev, TimeSpan.FromMilliseconds(100), NullLogger.Instance);
        source.Button += buttons.Enqueue;
        source.Start();
        source.SetActive(new HashSet<string> { "usb:1997:2433" });
        await WaitUntilAsync(() => source.Errors.ContainsKey("usb:1997:2433"), "Gerät nicht geöffnet");

        await SendAsync(keys, [.. SleepPress, .. SleepKernelRelease]);

        await WaitUntilAsync(() => buttons.Count == 2, "Tasten nicht gelesen");
        Assert.Equal([InputButtonEvent.Pressed, InputButtonEvent.Released], buttons.Select(b => b.Value));
        source.Stop();
    }

    [Fact]
    public async Task Ohne_Berechtigung_erscheint_ein_Fehler()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.UserName != "root", "Nur unter Linux ohne root");
        SysfsDevice(7, "AirMouse", "0003", "1997", "2433", "usb-1c1b000.usb-1.4/input0");
        var fifo = Fifo(7);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(fifo, UnixFileMode.None);
        }
        using var source = new EvdevInputSource(Sys, Dev, Dev, TimeSpan.FromMilliseconds(100), NullLogger.Instance);

        source.Start();
        source.SetActive(new HashSet<string> { "usb:1997:2433" });

        await WaitUntilAsync(() => source.Errors.ContainsKey("usb:1997:2433"), "Kein Fehler");
        Assert.Contains("keine Berechtigung", source.Errors["usb:1997:2433"]);
    }
}
