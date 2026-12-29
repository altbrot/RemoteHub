using System.Runtime.InteropServices;

namespace RemoteHub.Gpio;

/// <summary>
/// libc-Aufrufe für das GPIO-Zeichengerät <c>/dev/gpiochipN</c>, uAPI v2 (linux/gpio.h). Die Strukturen sind auf
/// armhf und x64 gleich groß (64-Bit-Felder ausgerichtet); Größen und Offsets mit gcc gegen die Kernel-Header geprüft.
/// </summary>
internal static partial class GpioNative
{
    private const string Libc = "libc.so.6";

    public const int O_RDWR = 0x2;
    public const int O_CLOEXEC = 0x80000;

    public const short POLLIN = 0x1;
    public const short POLLERR = 0x8;
    public const short POLLHUP = 0x10;
    public const short POLLNVAL = 0x20;

    public const int EPERM = 1;
    public const int EINTR = 4;
    public const int EACCES = 13;
    public const int EBUSY = 16;
    public const int EINVAL = 22;

    /// <summary>_IOR(0xB4, 0x01, struct gpiochip_info)</summary>
    public const nuint GPIO_GET_CHIPINFO_IOCTL = 0x8044B401;

    /// <summary>_IOWR(0xB4, 0x05, struct gpio_v2_line_info)</summary>
    public const nuint GPIO_V2_GET_LINEINFO_IOCTL = 0xC100B405;

    /// <summary>_IOWR(0xB4, 0x07, struct gpio_v2_line_request)</summary>
    public const nuint GPIO_V2_GET_LINE_IOCTL = 0xC250B407;

    /// <summary>_IOWR(0xB4, 0x0E, struct gpio_v2_line_values)</summary>
    public const nuint GPIO_V2_LINE_GET_VALUES_IOCTL = 0xC010B40E;

    /// <summary>_IOWR(0xB4, 0x0F, struct gpio_v2_line_values)</summary>
    public const nuint GPIO_V2_LINE_SET_VALUES_IOCTL = 0xC010B40F;

    public const int NameSize = 32;

    /// <summary>struct gpiochip_info: name[32], label[32], lines.</summary>
    public const int ChipInfoSize = 68;

    /// <summary>struct gpio_v2_line_info: name[32], consumer[32], offset @64, …</summary>
    public const int LineInfoSize = 256;
    public const int LineInfoOffset = 64;

    /// <summary>struct gpio_v2_line_request: offsets[64], consumer[32] @256, config @288, num_lines @560, fd @588.</summary>
    public const int LineRequestSize = 592;
    public const int RequestConsumer = 256;
    public const int RequestConfig = 288;
    public const int RequestNumLines = 560;
    public const int RequestFd = 588;

    /// <summary>struct gpio_v2_line_config: flags @0, num_attrs @8, attrs[10] @32 zu je 24 Byte (id @0, Wert @8, mask @16).</summary>
    public const int ConfigNumAttrs = 8;
    public const int ConfigAttrs = 32;
    public const int AttrValue = 8;
    public const int AttrMask = 16;

    public const uint GPIO_V2_LINE_ATTR_ID_DEBOUNCE = 3;

    /// <summary>struct gpio_v2_line_values: bits @0, mask @8.</summary>
    public const int LineValuesSize = 16;

    /// <summary>struct gpio_v2_line_event</summary>
    public const int LineEventSize = 48;

    public const ulong GPIO_V2_LINE_FLAG_ACTIVE_LOW = 1 << 1;
    public const ulong GPIO_V2_LINE_FLAG_INPUT = 1 << 2;
    public const ulong GPIO_V2_LINE_FLAG_OUTPUT = 1 << 3;
    public const ulong GPIO_V2_LINE_FLAG_EDGE_RISING = 1 << 4;
    public const ulong GPIO_V2_LINE_FLAG_EDGE_FALLING = 1 << 5;
    public const ulong GPIO_V2_LINE_FLAG_BIAS_PULL_UP = 1 << 8;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport(Libc, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int open(string path, int flags);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int ioctl(int fd, nuint request, Span<byte> argument);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial nint read(int fd, Span<byte> buffer, nint count);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int poll(Span<PollFd> fds, nuint count, int timeoutMs);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int close(int fd);

    public static string Describe(int errno) => errno switch
    {
        EBUSY => "belegt (von einem Treiber, Overlay oder anderen Programm)",
        EACCES or EPERM => "keine Berechtigung (udev-Regel aus install.sh, Gruppe remotehub)",
        _ => $"{Marshal.GetPInvokeErrorMessage(errno)} (errno {errno})",
    };
}

/// <summary>Fehler beim Zugriff auf einen GPIO, mit verständlicher Meldung; <see cref="Errno"/> bei Fehlern des Kernels.</summary>
public sealed class GpioException(string message, int? errno = null) : Exception(message)
{
    public int? Errno { get; } = errno;
}
