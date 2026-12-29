using System.Globalization;
using RemoteHub.Ir;

namespace RemoteHub.Probe;

/// <summary>IR ohne Hub testen: Hardware anzeigen, eine Taste anlernen, einen Code senden.</summary>
public static class IrProbe
{
    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0)
        {
            throw new UsageException("ir info | ir learn [sekunden] | ir send <code> [--repeats n]");
        }
        using var transceiver = new LircTransceiver();
        var hardware = transceiver.Hardware;
        switch (args[0])
        {
            case "info":
                Console.WriteLine($"Sender:    {hardware.Transmitter ?? "keiner"}");
                Console.WriteLine($"Empfänger: {hardware.Receiver ?? "keiner"}");
                Console.WriteLine($"Decoder:   {(hardware.Decoders.Count == 0 ? "keine eingeschaltet (nur Rohdaten; udev-Regel aus install.sh?)" : string.Join(", ", hardware.Decoders))}");
                if (hardware.Error is not null)
                {
                    Console.WriteLine($"Hinweis:   {hardware.Error}");
                }
                return hardware.CanSend ? 0 : 1;

            case "learn":
                var seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 15;
                Console.WriteLine($"Taste der Originalfernbedienung auf den Empfänger richten und drücken ({seconds} s) …");
                var result = await transceiver.LearnAsync(TimeSpan.FromSeconds(seconds), ct);
                if (result is null)
                {
                    Console.WriteLine("Nichts empfangen.");
                    return 1;
                }
                Console.WriteLine($"Code:      {result.Code}  ({result.Code.Describe()}, {result.Code.DefaultRepeats}× senden)");
                Console.WriteLine($"Rahmen:    {result.Frames}");
                if (result.Raw is not null && result.Raw != result.Code)
                {
                    Console.WriteLine($"Rohdaten:  {result.Raw}");
                }
                return 0;

            case "send" when args.Length >= 2:
                var repeats = 0;
                var parts = new List<string>();
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--repeats" && i + 1 < args.Length)
                    {
                        repeats = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        parts.Add(args[i]);
                    }
                }
                var code = IrCode.Parse(string.Join(' ', parts));
                repeats = repeats > 0 ? repeats : code.DefaultRepeats;
                await transceiver.SendAsync(code, repeats, ct);
                Console.WriteLine($"Gesendet: {code.Describe()} ({repeats}×) über {hardware.Transmitter}");
                return 0;

            default:
                throw new UsageException("ir info | ir learn [sekunden] | ir send <code> [--repeats n]");
        }
    }
}
