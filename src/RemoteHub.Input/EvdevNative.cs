using System.Runtime.InteropServices;

namespace RemoteHub.Input;

/// <summary>libc-Aufrufe für <c>/dev/input/eventN</c> (linux/input.h). Nummern gleich auf armhf und x64.</summary>
internal static partial class EvdevNative
{
    private const string Libc = "libc.so.6";

    public const int O_RDONLY = 0x0;
    public const int O_NONBLOCK = 0x800;
    public const int O_CLOEXEC = 0x80000;

    public const short POLLIN = 0x1;
    public const short POLLERR = 0x8;
    public const short POLLHUP = 0x10;
    public const short POLLNVAL = 0x20;

    public const int ENOENT = 2;
    public const int EINTR = 4;
    public const int EAGAIN = 11;
    public const int EACCES = 13;
    public const int EBUSY = 16;
    public const int ENODEV = 19;

    /// <summary>_IOW('E', 0x90, int): Gerät exklusiv belegen (Argument 1) oder freigeben (0). Das Argument ist der Wert selbst.</summary>
    public const nuint EVIOCGRAB = 0x40044590;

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
    public static partial int ioctl(int fd, nuint request, nint argument);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial nint read(int fd, Span<byte> buffer, nint count);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int poll(Span<PollFd> fds, nuint count, int timeoutMs);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int close(int fd);

    public static string Describe(int errno) => $"{Marshal.GetPInvokeErrorMessage(errno)} (errno {errno})";
}
