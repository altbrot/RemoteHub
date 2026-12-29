using System.Buffers.Binary;

namespace RemoteHub.Input;

/// <summary>Ein Ereignis aus <c>struct input_event</c>, ohne Zeitstempel.</summary>
internal readonly record struct RawInputEvent(ushort Type, ushort Code, int Value);

/// <summary>
/// Zerlegt gelesene <c>struct input_event</c>: Zeitstempel aus zwei Wörtern (32 Bit auf armhf, 64 Bit auf x64),
/// dann type (u16), code (u16), value (s32). Auf armhf also 16 Byte, auf x64 24 Byte.
/// </summary>
internal static class InputEventParser
{
    public const ushort EvSyn = 0x00;
    public const ushort EvKey = 0x01;
    public const ushort EvMsc = 0x04;
    public const ushort SynReport = 0;
    public const ushort SynDropped = 3;
    public const ushort MscScan = 0x04;

    /// <summary>Größe für diesen Prozess.</summary>
    public static int EventSize => Size(IntPtr.Size);

    public static int Size(int wordSize) => 2 * wordSize + 8;

    public static void Parse(ReadOnlySpan<byte> data, int wordSize, List<RawInputEvent> into)
    {
        var size = Size(wordSize);
        for (var offset = 0; offset + size <= data.Length; offset += size)
        {
            var e = data.Slice(offset + 2 * wordSize, 8);
            into.Add(new RawInputEvent(
                BinaryPrimitives.ReadUInt16LittleEndian(e),
                BinaryPrimitives.ReadUInt16LittleEndian(e[2..]),
                BinaryPrimitives.ReadInt32LittleEndian(e[4..])));
        }
    }
}
