namespace RemoteHub.Ir;

/// <summary>
/// Auswertung eines Mitschnitts im LIRC-Format „mode2“: 32-Bit-Werte mit Art (Puls, Pause, Zeitüberschreitung …) im
/// oberen Byte und der Länge in µs darunter. Eine gedrückte Taste sendet ihren Rahmen meist mehrfach; zum Senden
/// genügt der erste.
/// </summary>
public static class IrCapture
{
    public const uint Space = 0x00000000;
    public const uint Pulse = 0x01000000;
    public const uint Frequency = 0x02000000;
    public const uint Timeout = 0x03000000;
    public const uint Overflow = 0x04000000;
    private const uint TypeMask = 0xFF000000;
    private const uint ValueMask = 0x00FFFFFF;

    /// <summary>Längere Pausen trennen Rahmen (Sony: ≥ 18 ms zwischen Wiederholungen, längste Pause im Rahmen bei NEC 4,5 ms).</summary>
    public const int FrameGap = 12_000;

    public static uint Type(uint sample) => sample & TypeMask;

    public static int Value(uint sample) => (int)(sample & ValueMask);

    /// <summary>Zerlegt den Mitschnitt in Rahmen; jeder beginnt und endet mit einem Puls.</summary>
    public static List<List<int>> Frames(IEnumerable<uint> samples)
    {
        var frames = new List<List<int>>();
        List<int>? current = null;
        foreach (var sample in samples)
        {
            var type = Type(sample);
            var value = Value(sample);
            if (type == Pulse)
            {
                if (current is null)
                {
                    current = [];
                    frames.Add(current);
                }
                // Zwei Pulse hintereinander (kommt bei manchen Empfängern vor) zusammenfassen
                if (current.Count % 2 == 1)
                {
                    current[^1] += value;
                }
                else
                {
                    current.Add(value);
                }
            }
            else if (type == Space && current is not null)
            {
                if (value >= FrameGap)
                {
                    current = null;
                }
                else if (current.Count % 2 == 0)
                {
                    current[^1] += value;
                }
                else
                {
                    current.Add(value);
                }
            }
            else if (type is Timeout or Overflow)
            {
                current = null;
            }
        }
        foreach (var frame in frames.Where(f => f.Count % 2 == 0))
        {
            frame.RemoveAt(frame.Count - 1);
        }
        return frames.Where(f => f.Count > 0).ToList();
    }

    /// <summary>Erster vollständiger Rahmen als Rohdaten, Träger aus dem Mitschnitt, sonst 38 kHz.</summary>
    public static IrCode? FirstFrame(IReadOnlyList<uint> samples)
    {
        var frames = Frames(samples);
        // Sehr kurze Rahmen (z. B. NEC-Wiederholung: Puls, Pause, Puls) nur nehmen, wenn es nichts anderes gibt
        var frame = frames.FirstOrDefault(f => f.Count >= 7) ?? frames.FirstOrDefault();
        if (frame is null)
        {
            return null;
        }
        var carrier = samples.Where(s => Type(s) == Frequency).Select(Value).FirstOrDefault(f => f is >= 20_000 and <= 500_000);
        return IrCode.FromRaw(carrier > 0 ? carrier : IrCode.DefaultCarrier, frame);
    }
}
