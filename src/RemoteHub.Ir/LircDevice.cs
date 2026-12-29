using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemoteHub.Ir;

/// <summary>Fehler beim Zugriff auf ein LIRC-Gerät mit der errno-Nummer des Kernels.</summary>
public sealed class LircException(string message, int errno = 0) : IOException(errno == 0 ? message : $"{message}: {Marshal.GetPInvokeErrorMessage(errno)} (errno {errno})")
{
    public int Errno { get; } = errno;
}

/// <summary>
/// Ein IR-Gerät des Kernels (<c>/dev/lircN</c>), angesprochen über ioctl, read und write (linux/lirc.h).
/// Senden: Pulse (Rohdaten) oder Scancode (der Kernel kodiert das Protokoll und setzt den Träger); write kehrt erst
/// zurück, wenn das Signal gesendet ist. Empfangen: „mode2“ (Pulse und Pausen) oder Scancodes der Kernel-Decoder.
/// </summary>
internal sealed partial class LircDevice : IDisposable
{
    public const uint ModePulse = 0x2;
    public const uint ModeMode2 = 0x4;
    public const uint ModeScancode = 0x8;
    private const uint CanSendPulse = 0x2;
    private const uint CanSetSendCarrier = 0x100;
    private const uint CanReceiveMode2 = ModeMode2 << 16;
    private const uint CanReceiveScancode = ModeScancode << 16;

    /// <summary>struct lirc_scancode: timestamp (u64), flags (u16), rc_proto (u16), keycode (u32), scancode (u64).</summary>
    public const int ScancodeSize = 24;
    public const ushort ScancodeFlagRepeat = 2;

    private readonly Handle _handle;

    private LircDevice(string path, Handle handle, uint features)
    {
        Path = path;
        _handle = handle;
        Features = features;
    }

    public string Path { get; }

    public uint Features { get; }

    public bool CanSend => (Features & CanSendPulse) != 0;

    public bool CanSetCarrier => (Features & CanSetSendCarrier) != 0;

    public bool CanReceive => (Features & CanReceiveMode2) != 0;

    public bool CanDecode => (Features & CanReceiveScancode) != 0;

    public static LircDevice Open(string path)
    {
        var fd = Interop.open(path, Interop.O_RDWR | Interop.O_NONBLOCK | Interop.O_CLOEXEC);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno == Interop.EACCES
                ? new LircException($"{path}: keine Berechtigung (Dienstbenutzer in der Gruppe remotehub? udev-Regel aus install.sh)", errno)
                : new LircException(path, errno);
        }
        var handle = new Handle(fd);
        uint features = 0;
        if (Interop.ioctl(handle, Interop.LIRC_GET_FEATURES, ref features) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new LircException($"{path}: Fähigkeiten nicht lesbar", errno);
        }
        return new LircDevice(path, handle, features);
    }

    public void SetSendMode(uint mode) => Set(Interop.LIRC_SET_SEND_MODE, mode, "Sendemodus");

    public void SetReceiveMode(uint mode) => Set(Interop.LIRC_SET_REC_MODE, mode, "Empfangsmodus");

    public void SetCarrier(int hertz) => Set(Interop.LIRC_SET_SEND_CARRIER, (uint)hertz, "Träger");

    private void Set(nuint request, uint value, string what)
    {
        if (Interop.ioctl(_handle, request, ref value) != 0)
        {
            throw new LircException($"{Path}: {what} {value} nicht einstellbar", Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Rohdaten senden: Puls, Pause, Puls … in µs, ungerade Anzahl.</summary>
    public void SendPulses(IReadOnlyList<int> durations)
    {
        var buffer = new byte[durations.Count * 4];
        for (var i = 0; i < durations.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(i * 4), (uint)durations[i]);
        }
        Write(buffer);
    }

    public void SendScancode(IrProtocol protocol, uint scancode)
    {
        var buffer = new byte[ScancodeSize];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)protocol);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(16), scancode);
        Write(buffer);
    }

    private void Write(byte[] buffer)
    {
        var written = Interop.write(_handle, buffer, buffer.Length);
        if (written < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno == Interop.EINVAL
                ? new LircException($"{Path}: Code wird nicht angenommen (Protokoll oder Scancode ungültig?)", errno)
                : new LircException($"{Path}: Senden fehlgeschlagen", errno);
        }
    }

    /// <summary>Liest, was da ist. 0 = nichts (nicht blockierend).</summary>
    public int Read(Span<byte> buffer)
    {
        var read = Interop.read(_handle, buffer, buffer.Length);
        if (read < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno is Interop.EAGAIN or Interop.EINTR)
            {
                return 0;
            }
            throw new LircException($"{Path}: Lesen fehlgeschlagen", errno);
        }
        return (int)read;
    }

    /// <summary>Wartet, bis etwas zu lesen ist oder die Zeit um ist.</summary>
    public bool WaitReadable(int timeoutMs)
    {
        var added = false;
        _handle.DangerousAddRef(ref added);
        try
        {
            Span<Interop.PollFd> fds = [new() { Fd = (int)_handle.DangerousGetHandle(), Events = Interop.POLLIN }];
            return Interop.poll(fds, 1, timeoutMs) > 0;
        }
        finally
        {
            if (added)
            {
                _handle.DangerousRelease();
            }
        }
    }

    public void Dispose() => _handle.Dispose();

    private sealed class Handle : SafeHandleMinusOneIsInvalid
    {
        public Handle() : base(true)
        {
        }

        public Handle(int fd) : base(true) => SetHandle(fd);

        protected override bool ReleaseHandle() => Interop.close((int)handle) == 0;
    }

    private static partial class Interop
    {
        private const string Libc = "libc.so.6";

        public const int O_RDWR = 0x2;
        public const int O_NONBLOCK = 0x800;
        public const int O_CLOEXEC = 0x80000;
        public const short POLLIN = 0x1;
        public const int EINTR = 4;
        public const int EAGAIN = 11;
        public const int EACCES = 13;
        public const int EINVAL = 22;

        // _IOR('i', n, __u32) = 0x80046900 | n, _IOW('i', n, __u32) = 0x40046900 | n (gleich auf armhf und x64)
        public const nuint LIRC_GET_FEATURES = 0x80046900;
        public const nuint LIRC_SET_SEND_MODE = 0x40046911;
        public const nuint LIRC_SET_REC_MODE = 0x40046912;
        public const nuint LIRC_SET_SEND_CARRIER = 0x40046913;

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
        public static partial int ioctl(Handle fd, nuint request, ref uint value);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial nint read(Handle fd, Span<byte> buffer, nint count);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial nint write(Handle fd, ReadOnlySpan<byte> buffer, nint count);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int poll(Span<PollFd> fds, nuint count, int timeoutMs);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int close(int fd);
    }
}
