using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using static RemoteHub.Gpio.GpioNative;

namespace RemoteHub.Gpio;

/// <summary>Ein GPIO-Chip, wie ihn <c>GPIO_GET_CHIPINFO_IOCTL</c> meldet (z. B. <c>gpiochip0</c>, <c>1c20800.pinctrl</c>, 224 Leitungen).</summary>
public sealed record GpioChipInfo(string Path, string Name, string Label, int Lines);

internal static class GpioChips
{
    /// <summary>Alle Chips unter <c>/dev</c>, nach Nummer sortiert. Leer, wenn es keine gibt (Windows, WSL).</summary>
    public static IReadOnlyList<GpioChipInfo> Find(string directory = "/dev")
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }
        var chips = new List<GpioChipInfo>();
        foreach (var path in Directory.EnumerateFiles(directory, "gpiochip*")
                     .OrderBy(p => int.TryParse(System.IO.Path.GetFileName(p)["gpiochip".Length..], out var n) ? n : int.MaxValue))
        {
            chips.Add(ReadInfo(path));
        }
        return chips;
    }

    private static GpioChipInfo ReadInfo(string path)
    {
        var fd = Open(path);
        try
        {
            Span<byte> info = stackalloc byte[ChipInfoSize];
            info.Clear();
            Check(ioctl(fd, GPIO_GET_CHIPINFO_IOCTL, info), $"{path}: Chip-Info");
            return new GpioChipInfo(path, CString(info[..NameSize]), CString(info[NameSize..(2 * NameSize)]),
                (int)BinaryPrimitives.ReadUInt32LittleEndian(info[(2 * NameSize)..]));
        }
        finally
        {
            close(fd);
        }
    }

    /// <summary>Namen der Leitungen; leer, wo der Kernel keinen vergibt (bei Allwinner meist alle).</summary>
    public static IReadOnlyList<string> LineNames(GpioChipInfo chip)
    {
        var fd = Open(chip.Path);
        try
        {
            var names = new string[chip.Lines];
            Span<byte> info = stackalloc byte[LineInfoSize];
            for (var i = 0; i < chip.Lines; i++)
            {
                info.Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(info[LineInfoOffset..], (uint)i);
                names[i] = ioctl(fd, GPIO_V2_GET_LINEINFO_IOCTL, info) < 0 ? "" : CString(info[..NameSize]);
            }
            return names;
        }
        finally
        {
            close(fd);
        }
    }

    internal static int Open(string path)
    {
        var fd = open(path, O_RDWR | O_CLOEXEC);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw new GpioException($"{path}: {Describe(errno)}", errno);
        }
        return fd;
    }

    internal static void Check(int result, string what)
    {
        if (result < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw new GpioException($"{what}: {Describe(errno)}", errno);
        }
    }

    private static string CString(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }
}

/// <summary>Eine angeforderte Leitung (eigener Dateideskriptor). Solange sie offen ist, gehört sie dem Hub.</summary>
internal sealed class GpioLine : IDisposable
{
    private int _fd;

    private GpioLine(int fd) => _fd = fd;

    public int Fd => _fd;

    /// <summary>Ausgang, anfangs aus.</summary>
    public static GpioLine Output(GpioChipInfo chip, int offset, string consumer) =>
        Request(chip, offset, consumer, GPIO_V2_LINE_FLAG_OUTPUT, debounce: TimeSpan.Zero);

    /// <summary>
    /// Eingang gegen GND mit Pull-up: gedrückt = 1 (active low). Meldet beide Flanken; der Kernel entprellt
    /// (<paramref name="debounce"/>), notfalls in Software.
    /// </summary>
    public static GpioLine Button(GpioChipInfo chip, int offset, string consumer, TimeSpan debounce) =>
        Request(chip, offset, consumer,
            GPIO_V2_LINE_FLAG_INPUT | GPIO_V2_LINE_FLAG_ACTIVE_LOW | GPIO_V2_LINE_FLAG_BIAS_PULL_UP
            | GPIO_V2_LINE_FLAG_EDGE_RISING | GPIO_V2_LINE_FLAG_EDGE_FALLING,
            debounce);

    private static GpioLine Request(GpioChipInfo chip, int offset, string consumer, ulong flags, TimeSpan debounce)
    {
        var chipFd = GpioChips.Open(chip.Path);
        try
        {
            Span<byte> request = stackalloc byte[LineRequestSize];
            request.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(request, (uint)offset);
            var name = Encoding.ASCII.GetBytes(consumer);
            name.AsSpan(0, Math.Min(name.Length, NameSize - 1)).CopyTo(request[RequestConsumer..]);
            BinaryPrimitives.WriteUInt64LittleEndian(request[RequestConfig..], flags);
            if (debounce > TimeSpan.Zero)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(request[(RequestConfig + ConfigNumAttrs)..], 1);
                var attr = request[(RequestConfig + ConfigAttrs)..];
                BinaryPrimitives.WriteUInt32LittleEndian(attr, GPIO_V2_LINE_ATTR_ID_DEBOUNCE);
                BinaryPrimitives.WriteUInt32LittleEndian(attr[AttrValue..], (uint)(debounce.Ticks / TimeSpan.TicksPerMicrosecond));
                // Gilt für die erste (einzige) Leitung der Anforderung
                BinaryPrimitives.WriteUInt64LittleEndian(attr[AttrMask..], 1);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(request[RequestNumLines..], 1);
            GpioChips.Check(ioctl(chipFd, GPIO_V2_GET_LINE_IOCTL, request), $"{chip.Name} Leitung {offset}");
            return new GpioLine(BinaryPrimitives.ReadInt32LittleEndian(request[RequestFd..]));
        }
        finally
        {
            close(chipFd);
        }
    }

    public void Set(bool value)
    {
        Span<byte> values = stackalloc byte[LineValuesSize];
        BinaryPrimitives.WriteUInt64LittleEndian(values, value ? 1UL : 0UL);
        BinaryPrimitives.WriteUInt64LittleEndian(values[8..], 1);
        GpioChips.Check(ioctl(_fd, GPIO_V2_LINE_SET_VALUES_IOCTL, values), "GPIO setzen");
    }

    /// <summary>Logischer Wert (active low berücksichtigt, bei Entprellung der entprellte).</summary>
    public bool Get()
    {
        Span<byte> values = stackalloc byte[LineValuesSize];
        values.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(values[8..], 1);
        GpioChips.Check(ioctl(_fd, GPIO_V2_LINE_GET_VALUES_IOCTL, values), "GPIO lesen");
        return (BinaryPrimitives.ReadUInt64LittleEndian(values) & 1) != 0;
    }

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0)
        {
            close(fd);
        }
    }
}
