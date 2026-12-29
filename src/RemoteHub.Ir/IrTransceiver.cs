using System.Buffers.Binary;
using System.Diagnostics;

namespace RemoteHub.Ir;

/// <summary>
/// Gefundene IR-Hardware. <paramref name="Decoders"/>: eingeschaltete Kernel-Decoder des Empfängers (z. B. „nec“);
/// ohne sie liefert das Anlernen nur Rohdaten. <paramref name="Error"/> erklärt, was fehlt.
/// </summary>
public sealed record IrHardware(string? Transmitter, string? Receiver, IReadOnlyList<string> Decoders, string? Error)
{
    public bool CanSend => Transmitter is not null;

    public bool CanLearn => Receiver is not null;
}

/// <summary>Ergebnis des Anlernens. <paramref name="Code"/> ist der Vorschlag: erkanntes Protokoll, sonst Rohdaten.</summary>
public sealed record IrLearnResult(IrCode Code, IrCode? Raw, int Frames);

/// <summary>IR senden und anlernen; in Tests nachgebildet.</summary>
public interface IIrTransceiver
{
    IrHardware Hardware { get; }

    /// <summary>Sucht die Hardware neu, z. B. nachdem Overlays eingerichtet wurden.</summary>
    IrHardware Refresh();

    /// <summary>Sendet den Code <paramref name="repeats"/> Mal. Sendungen laufen nacheinander, nie gleichzeitig.</summary>
    Task SendAsync(IrCode code, int repeats, CancellationToken ct);

    /// <summary>Wartet bis zu <paramref name="timeout"/> auf eine Taste der Originalfernbedienung; null, wenn keine kam.</summary>
    Task<IrLearnResult?> LearnAsync(TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// IR über die LIRC-Geräte des Kernels. Welches <c>/dev/lircN</c> sendet und welches empfängt, ist nicht fest und
/// wird über die Fähigkeiten ermittelt (am Pi: gpio-ir-tx sendet, sunxi-cir empfängt).
/// </summary>
public sealed class LircTransceiver : IIrTransceiver, IDisposable
{
    /// <summary>Pause zwischen Wiederholungen eines Rahmens (Sony: Rahmenabstand 45 ms).</summary>
    private static readonly TimeSpan RepeatGap = TimeSpan.FromMilliseconds(25);

    /// <summary>Nach dem letzten empfangenen Wert gilt die Taste als losgelassen.</summary>
    private static readonly TimeSpan ReleaseGap = TimeSpan.FromMilliseconds(300);

    /// <summary>Längstens so lange wird nach dem ersten Puls mitgeschnitten (gehaltene Taste).</summary>
    private static readonly TimeSpan MaxCapture = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _learnLock = new(1, 1);
    private readonly Lock _gate = new();
    private readonly string _deviceDirectory;
    private IrHardware? _hardware;
    private LircDevice? _transmitter;

    public LircTransceiver() : this("/dev")
    {
    }

    internal LircTransceiver(string deviceDirectory) => _deviceDirectory = deviceDirectory;

    public IrHardware Hardware
    {
        get
        {
            lock (_gate)
            {
                return _hardware ??= Discover();
            }
        }
    }

    public IrHardware Refresh()
    {
        lock (_gate)
        {
            _transmitter?.Dispose();
            _transmitter = null;
            return _hardware = Discover();
        }
    }

    private IrHardware Discover()
    {
        var paths = Directory.Exists(_deviceDirectory)
            ? Directory.GetFiles(_deviceDirectory, "lirc*").Order(StringComparer.Ordinal).ToList()
            : [];
        if (paths.Count == 0)
        {
            return new IrHardware(null, null, [], "Kein /dev/lirc* gefunden: Overlays für IR-Sender und -Empfänger eingerichtet? (hardware/README.md)");
        }
        string? transmitter = null;
        string? receiver = null;
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                using var device = LircDevice.Open(path);
                if (device.CanSend && transmitter is null)
                {
                    transmitter = path;
                }
                if (device.CanReceive && receiver is null)
                {
                    receiver = path;
                }
            }
            catch (LircException ex)
            {
                errors.Add(ex.Message);
            }
        }
        var missing = new List<string>();
        if (transmitter is null)
        {
            missing.Add("kein Sender");
        }
        if (receiver is null)
        {
            missing.Add("kein Empfänger");
        }
        var error = missing.Count == 0 ? null : string.Join(", ", missing) + (errors.Count > 0 ? $" ({string.Join("; ", errors)})" : "");
        return new IrHardware(transmitter, receiver, receiver is null ? [] : Decoders(receiver), error);
    }

    /// <summary>
    /// Eingeschaltete Decoder aus <c>/sys/class/lirc/lircN/device/protocols</c> (das rc-Gerät des Empfängers),
    /// dort in eckigen Klammern, z. B. „lirc [nec] rc-5 …“. „lirc“ (Rohdaten) zählt nicht.
    /// </summary>
    private static IReadOnlyList<string> Decoders(string receiver)
    {
        try
        {
            var file = Path.Combine("/sys/class/lirc", Path.GetFileName(receiver), "device", "protocols");
            return ParseProtocols(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseProtocols(string text) =>
        [.. text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.StartsWith('[') && p.EndsWith(']'))
            .Select(p => p[1..^1])
            .Where(p => p != "lirc")];

    public async Task SendAsync(IrCode code, int repeats, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            for (var i = 0; i < Math.Max(1, repeats); i++)
            {
                if (i > 0)
                {
                    await Task.Delay(RepeatGap, ct);
                }
                await Task.Run(() => SendOnce(code), ct);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private void SendOnce(IrCode code)
    {
        var device = Transmitter();
        try
        {
            if (code.Protocol is { } protocol)
            {
                device.SetSendMode(LircDevice.ModeScancode);
                device.SendScancode(protocol, code.Scancode);
            }
            else
            {
                device.SetSendMode(LircDevice.ModePulse);
                if (device.CanSetCarrier)
                {
                    device.SetCarrier(code.Carrier);
                }
                device.SendPulses(code.Durations);
            }
        }
        catch (LircException ex) when (ex.Errno is 19 or 5) // ENODEV, EIO: Gerät weg, beim nächsten Mal neu öffnen
        {
            lock (_gate)
            {
                _transmitter?.Dispose();
                _transmitter = null;
            }
            throw;
        }
    }

    private LircDevice Transmitter()
    {
        lock (_gate)
        {
            if (_transmitter is not null)
            {
                return _transmitter;
            }
            var path = (_hardware ??= Discover()).Transmitter
                ?? throw new LircException($"Kein IR-Sender: {_hardware.Error}");
            return _transmitter = LircDevice.Open(path);
        }
    }

    public async Task<IrLearnResult?> LearnAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (!await _learnLock.WaitAsync(0, ct))
        {
            throw new InvalidOperationException("Es wird schon angelernt");
        }
        try
        {
            var path = Hardware.Receiver ?? throw new LircException($"Kein IR-Empfänger: {Hardware.Error}");
            return await Task.Run(() => Capture(path, timeout, ct), ct);
        }
        finally
        {
            _learnLock.Release();
        }
    }

    /// <summary>
    /// Schneidet eine Taste mit: Rohdaten über einen Zugang im Modus „mode2“, parallel die erkannten Scancodes über
    /// einen zweiten Zugang (die Kernel-Decoder müssen dafür eingeschaltet sein, siehe udev-Regel).
    /// </summary>
    private static IrLearnResult? Capture(string path, TimeSpan timeout, CancellationToken ct)
    {
        using var raw = LircDevice.Open(path);
        raw.SetReceiveMode(LircDevice.ModeMode2);
        LircDevice? decoded = null;
        if (raw.CanDecode)
        {
            try
            {
                decoded = LircDevice.Open(path);
                decoded.SetReceiveMode(LircDevice.ModeScancode);
            }
            catch (LircException)
            {
                decoded?.Dispose();
                decoded = null;
            }
        }
        try
        {
            // Was vor dem Start im Puffer lag, gehört nicht zum Anlernen
            Drain(raw);
            if (decoded is not null)
            {
                Drain(decoded);
            }

            var samples = new List<uint>();
            var scancodes = new List<IrCode>();
            var buffer = new byte[4096];
            var watch = Stopwatch.StartNew();
            TimeSpan? first = null;
            var last = TimeSpan.Zero;
            while (!ct.IsCancellationRequested)
            {
                var now = watch.Elapsed;
                if (first is null && now > timeout)
                {
                    return null;
                }
                if (first is not null && (now - last > ReleaseGap || now - first > MaxCapture))
                {
                    break;
                }
                if (raw.WaitReadable(50))
                {
                    var length = raw.Read(buffer);
                    for (var i = 0; i + 4 <= length; i += 4)
                    {
                        var sample = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i));
                        var type = IrCapture.Type(sample);
                        if (first is null && type != IrCapture.Pulse)
                        {
                            continue;
                        }
                        samples.Add(sample);
                        if (type == IrCapture.Pulse)
                        {
                            first ??= watch.Elapsed;
                            last = watch.Elapsed;
                        }
                    }
                }
                if (decoded is not null)
                {
                    ReadScancodes(decoded, scancodes);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (decoded is not null)
            {
                ReadScancodes(decoded, scancodes);
            }

            var rawCode = IrCapture.FirstFrame(samples);
            var suggested = scancodes.FirstOrDefault() ?? rawCode;
            return suggested is null ? null : new IrLearnResult(suggested, rawCode, IrCapture.Frames(samples).Count);
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    private static void Drain(LircDevice device)
    {
        var buffer = new byte[4096];
        while (device.Read(buffer) > 0)
        {
        }
    }

    /// <summary>Erkannte Scancodes ohne Wiederholungsmeldungen (NEC sendet beim Halten nur kurze Wiederholungsrahmen).</summary>
    private static void ReadScancodes(LircDevice device, List<IrCode> scancodes)
    {
        var buffer = new byte[LircDevice.ScancodeSize * 16];
        int length;
        while ((length = device.Read(buffer)) > 0)
        {
            for (var i = 0; i + LircDevice.ScancodeSize <= length; i += LircDevice.ScancodeSize)
            {
                var entry = buffer.AsSpan(i, LircDevice.ScancodeSize);
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]);
                var protocol = BinaryPrimitives.ReadUInt16LittleEndian(entry[10..]);
                var scancode = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
                if ((flags & LircDevice.ScancodeFlagRepeat) == 0 && Enum.IsDefined((IrProtocol)protocol) && scancode <= uint.MaxValue)
                {
                    scancodes.Add(IrCode.FromScancode((IrProtocol)protocol, (uint)scancode));
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _transmitter?.Dispose();
            _transmitter = null;
        }
    }
}
