using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemoteHub.Bluetooth;

/// <summary>Fehler eines Bluetooth-Sockets mit der errno-Nummer des Kernels.</summary>
public sealed class BluetoothSocketException(string operation, int errno)
    : IOException($"{operation}: {Marshal.GetPInvokeErrorMessage(errno)} (errno {errno})")
{
    public int Errno { get; } = errno;

    /// <summary>Gegenstelle nicht erreichbar (aus, außer Reichweite): später erneut versuchen.</summary>
    public bool IsUnreachable => Errno is 110 or 112 or 113; // ETIMEDOUT, EHOSTDOWN, EHOSTUNREACH
}

/// <summary>
/// L2CAP-Socket für klassisches Bluetooth (BR/EDR), direkt über die Linux-Socket-Schnittstelle, weil .NET
/// AF_BLUETOOTH nicht kennt. Alle Sockets sind nicht blockierend; gewartet wird mit poll().
/// </summary>
internal sealed partial class L2capSocket : IDisposable
{
    /// <summary>Verschlüsselte Verbindung mit gekoppeltem Schlüssel; „Just Works“ reicht (kein MITM-Schutz nötig).</summary>
    private const byte SecurityMedium = 2;

    private readonly SocketHandle _handle;

    private L2capSocket(SocketHandle handle, string? remoteAddress)
    {
        _handle = handle;
        RemoteAddress = remoteAddress;
    }

    /// <summary>Adresse der Gegenstelle (bei angenommenen und aufgebauten Verbindungen).</summary>
    public string? RemoteAddress { get; }

    /// <summary>
    /// Lauscht auf einem PSM. PSMs unter 0x1001 (z. B. 17 und 19 für HID) brauchen CAP_NET_BIND_SERVICE.
    /// <paramref name="localAddress"/> null = alle Adapter.
    /// </summary>
    public static L2capSocket Listen(string? localAddress, ushort psm, int backlog = 2)
    {
        var handle = Create();
        try
        {
            Bind(handle, localAddress, psm);
            Check(Interop.listen(handle, backlog), "listen");
            return new L2capSocket(handle, null);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Baut eine Verbindung auf; Kopplung und Verschlüsselung erledigt der Kernel dabei.</summary>
    public static async Task<L2capSocket> ConnectAsync(string? localAddress, string remoteAddress, ushort psm, TimeSpan timeout, CancellationToken ct)
    {
        var handle = Create();
        try
        {
            Bind(handle, localAddress, 0);
            var address = SocketAddress(remoteAddress, psm);
            if (Interop.connect(handle, address, address.Length) != 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno != Interop.EINPROGRESS)
                {
                    throw new BluetoothSocketException("connect", errno);
                }
            }
            var deadline = DateTime.UtcNow + timeout;
            while (Poll(handle, Interop.POLLOUT, 0) == 0)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new BluetoothSocketException("connect", Interop.ETIMEDOUT);
                }
                await Task.Delay(50, ct);
            }
            var error = 0;
            var length = sizeof(int);
            Check(Interop.getsockopt(handle, Interop.SOL_SOCKET, Interop.SO_ERROR, ref error, ref length), "getsockopt");
            if (error != 0)
            {
                throw new BluetoothSocketException("connect", error);
            }
            return new L2capSocket(handle, remoteAddress);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Nimmt eine Verbindung an, wenn eine wartet (nach <see cref="WaitAny"/>), sonst null.</summary>
    public L2capSocket? TryAccept()
    {
        var address = new byte[Interop.SockAddrL2Size];
        var length = address.Length;
        var fd = Interop.accept4(_handle, address, ref length, Interop.SOCK_NONBLOCK | Interop.SOCK_CLOEXEC);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno is Interop.EAGAIN or Interop.EINTR)
            {
                return null;
            }
            throw new BluetoothSocketException("accept", errno);
        }
        return new L2capSocket(new SocketHandle(fd), FormatAddress(address.AsSpan(4, 6)));
    }

    /// <summary>Liest ein Paket. 0 = Verbindung beendet, -1 = gerade nichts da.</summary>
    public int Receive(Span<byte> buffer)
    {
        var read = Interop.read(_handle, buffer, buffer.Length);
        if (read < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno is Interop.EAGAIN or Interop.EINTR)
            {
                return -1;
            }
            if (errno is Interop.ECONNRESET or Interop.ENOTCONN)
            {
                return 0;
            }
            throw new BluetoothSocketException("read", errno);
        }
        return (int)read;
    }

    /// <summary>Schickt ein Paket. Ist der Sendepuffer voll, wird bis zu einer Sekunde gewartet.</summary>
    public void Send(ReadOnlySpan<byte> packet)
    {
        for (var attempt = 0; ; attempt++)
        {
            var written = Interop.write(_handle, packet, packet.Length);
            if (written >= 0)
            {
                return;
            }
            var errno = Marshal.GetLastPInvokeError();
            if (errno is not (Interop.EAGAIN or Interop.EINTR) || attempt > 0)
            {
                throw new BluetoothSocketException("write", errno);
            }
            Poll(_handle, Interop.POLLOUT, 1000);
        }
    }

    /// <summary>
    /// Wartet, bis einer der Sockets lesbar ist oder die Zeit um ist. Liefert pro Socket, ob er lesbar
    /// (oder geschlossen) ist.
    /// </summary>
    public static bool[] WaitAny(IReadOnlyList<L2capSocket> sockets, int timeoutMs)
    {
        var fds = new Interop.PollFd[sockets.Count];
        var added = new bool[sockets.Count];
        try
        {
            for (var i = 0; i < sockets.Count; i++)
            {
                sockets[i]._handle.DangerousAddRef(ref added[i]);
                fds[i] = new Interop.PollFd { Fd = (int)sockets[i]._handle.DangerousGetHandle(), Events = Interop.POLLIN };
            }
            var result = Interop.poll(fds, (nuint)fds.Length, timeoutMs);
            if (result < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno != Interop.EINTR)
                {
                    throw new BluetoothSocketException("poll", errno);
                }
                return new bool[sockets.Count];
            }
            return [.. fds.Select(f => f.Revents != 0)];
        }
        finally
        {
            for (var i = 0; i < sockets.Count; i++)
            {
                if (added[i])
                {
                    sockets[i]._handle.DangerousRelease();
                }
            }
        }
    }

    public void Dispose() => _handle.Dispose();

    private static SocketHandle Create()
    {
        var fd = Interop.socket(Interop.AF_BLUETOOTH, Interop.SOCK_SEQPACKET | Interop.SOCK_NONBLOCK | Interop.SOCK_CLOEXEC, Interop.BTPROTO_L2CAP);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno == Interop.EAFNOSUPPORT
                ? new BluetoothSocketException("socket (Kernel ohne Bluetooth?)", errno)
                : new BluetoothSocketException("socket", errno);
        }
        var handle = new SocketHandle(fd);
        Span<byte> security = [SecurityMedium, 0];
        if (Interop.setsockopt(handle, Interop.SOL_BLUETOOTH, Interop.BT_SECURITY, security, security.Length) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new BluetoothSocketException("setsockopt BT_SECURITY", errno);
        }
        return handle;
    }

    private static void Bind(SocketHandle handle, string? localAddress, ushort psm)
    {
        var address = SocketAddress(localAddress ?? "00:00:00:00:00:00", psm);
        var result = Interop.bind(handle, address, address.Length);
        if (result != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno switch
            {
                Interop.EADDRINUSE => new BluetoothSocketException(
                    $"bind PSM {psm} (belegt: läuft der Hub noch, oder ist das BlueZ-Plugin „input“ an? Dann scripts/pi/install.sh ausführen)", errno),
                Interop.EACCES => new BluetoothSocketException($"bind PSM {psm} (braucht root oder CAP_NET_BIND_SERVICE)", errno),
                _ => new BluetoothSocketException($"bind PSM {psm}", errno),
            };
        }
    }

    private static int Poll(SocketHandle handle, short events, int timeoutMs)
    {
        var added = false;
        handle.DangerousAddRef(ref added);
        try
        {
            Span<Interop.PollFd> fds = [new() { Fd = (int)handle.DangerousGetHandle(), Events = events }];
            var result = Interop.poll(fds, 1, timeoutMs);
            return result < 0 ? 0 : result;
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    private static void Check(int result, string operation)
    {
        if (result != 0)
        {
            throw new BluetoothSocketException(operation, Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>struct sockaddr_l2: Familie, PSM (little endian), Adresse (Bytes umgekehrt), CID, Adresstyp (0 = BR/EDR).</summary>
    internal static byte[] SocketAddress(string address, ushort psm)
    {
        var bytes = new byte[Interop.SockAddrL2Size];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, Interop.AF_BLUETOOTH);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), psm);
        ParseAddress(address).CopyTo(bytes.AsSpan(4));
        return bytes;
    }

    /// <summary>„48:B0:2D:5E:A1:C3“ → bdaddr_t (niederwertigstes Byte zuerst).</summary>
    internal static byte[] ParseAddress(string address)
    {
        var parts = address.Split(':');
        if (parts.Length != 6)
        {
            throw new FormatException($"Ungültige Bluetooth-Adresse: {address}");
        }
        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            bytes[5 - i] = byte.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return bytes;
    }

    internal static string FormatAddress(ReadOnlySpan<byte> bdaddr) =>
        $"{bdaddr[5]:X2}:{bdaddr[4]:X2}:{bdaddr[3]:X2}:{bdaddr[2]:X2}:{bdaddr[1]:X2}:{bdaddr[0]:X2}";

    private sealed class SocketHandle : SafeHandleMinusOneIsInvalid
    {
        public SocketHandle() : base(true)
        {
        }

        public SocketHandle(int fd) : base(true) => SetHandle(fd);

        protected override bool ReleaseHandle() => Interop.close((int)handle) == 0;
    }

    private static partial class Interop
    {
        private const string Libc = "libc.so.6";

        public const ushort AF_BLUETOOTH = 31;
        public const int SOCK_SEQPACKET = 5;
        public const int SOCK_NONBLOCK = 0x800;
        public const int SOCK_CLOEXEC = 0x80000;
        public const int BTPROTO_L2CAP = 0;
        public const int SOL_SOCKET = 1;
        public const int SO_ERROR = 4;
        public const int SOL_BLUETOOTH = 274;
        public const int BT_SECURITY = 4;
        public const int SockAddrL2Size = 14;
        public const short POLLIN = 0x1;
        public const short POLLOUT = 0x4;

        public const int EINTR = 4;
        public const int EAGAIN = 11;
        public const int EACCES = 13;
        public const int EAFNOSUPPORT = 97;
        public const int EADDRINUSE = 98;
        public const int ECONNRESET = 104;
        public const int ENOTCONN = 107;
        public const int ETIMEDOUT = 110;
        public const int EHOSTDOWN = 112;
        public const int EHOSTUNREACH = 113;
        public const int EINPROGRESS = 115;

        [StructLayout(LayoutKind.Sequential)]
        public struct PollFd
        {
            public int Fd;
            public short Events;
            public short Revents;
        }

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int socket(int domain, int type, int protocol);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int bind(SocketHandle fd, ReadOnlySpan<byte> address, int length);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int listen(SocketHandle fd, int backlog);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int accept4(SocketHandle fd, Span<byte> address, ref int length, int flags);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int connect(SocketHandle fd, ReadOnlySpan<byte> address, int length);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int setsockopt(SocketHandle fd, int level, int name, ReadOnlySpan<byte> value, int length);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int getsockopt(SocketHandle fd, int level, int name, ref int value, ref int length);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial nint read(SocketHandle fd, Span<byte> buffer, nint count);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial nint write(SocketHandle fd, ReadOnlySpan<byte> buffer, nint count);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int poll(Span<PollFd> fds, nuint count, int timeoutMs);

        [LibraryImport(Libc, SetLastError = true)]
        public static partial int close(int fd);
    }
}
