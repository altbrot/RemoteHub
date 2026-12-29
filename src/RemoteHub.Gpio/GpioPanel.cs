using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core.Panel;
using static RemoteHub.Gpio.GpioNative;

namespace RemoteHub.Gpio;

/// <summary>
/// Status-LED (drei Ausgänge, je Farbe ein Transistor) und Taster (Eingang gegen GND) über das GPIO-Zeichengerät.
/// Den Taster liest ein eigener Thread mit <c>poll()</c>. Ohne <c>/dev/gpiochip*</c> (Windows, WSL) bleibt alles aus.
/// In Mischfarben taktet ein zweiter Thread Grün (<see cref="PanelOptions.GreenInMix"/>), sonst schläft er.
/// </summary>
public sealed class GpioPanel(ILogger<GpioPanel> logger) : IPanelHardware
{
    private const string Consumer = "remotehub";
    private const int PollTimeoutMs = 500;

    /// <summary>Periode des Taktes für Grün: 4 ms (250 Hz), zu schnell zum Flackern, grob genug für <c>Thread.Sleep</c>.</summary>
    internal const int GreenPeriodMs = 4;

    /// <summary>Auf der Trägerplatine entprellt schon ein RC-Glied (1 ms); das hier fängt den Rest.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(20);

    private readonly Lock _ledGate = new();
    private GpioLine? _red, _green, _blue, _button;
    private Thread? _thread, _dimThread;
    private readonly ManualResetEventSlim _dimWake = new(false);
    private volatile bool _dimming;
    private int _greenOnMs = GreenPeriodMs;
    private volatile bool _stopping;
    private Action<bool>? _buttonChanged;

    public PanelHardwareStatus Open(PanelOptions options, Action<bool> buttonChanged)
    {
        if (!OperatingSystem.IsLinux())
        {
            return PanelHardwareStatus.None("nur unter Linux");
        }
        IReadOnlyList<GpioChipInfo> chips;
        try
        {
            chips = GpioChips.Find();
        }
        catch (GpioException ex)
        {
            logger.LogWarning("Status-LED und Taster: {Message}", ex.Message);
            return PanelHardwareStatus.None(ex.Message);
        }
        if (chips.Count == 0)
        {
            return PanelHardwareStatus.None("keine GPIOs (/dev/gpiochip*)");
        }

        var names = new Dictionary<string, IReadOnlyList<string>>();
        IReadOnlyList<string> LineNames(GpioChipInfo chip)
        {
            if (!names.TryGetValue(chip.Path, out var list))
            {
                names[chip.Path] = list = GpioChips.LineNames(chip);
            }
            return list;
        }

        string Where(string pin, GpioChipInfo chip, int offset) => $"{pin} ({chip.Name}:{offset})";

        var parts = new List<string>();
        var led = false;
        var lines = new List<GpioLine>();
        try
        {
            var where = new List<string>();
            foreach (var pin in new[] { options.LedRed, options.LedGreen, options.LedBlue })
            {
                var (chip, offset) = GpioPinResolver.Resolve(pin, chips, LineNames);
                lines.Add(GpioLine.Output(chip, offset, Consumer));
                where.Add(Where(pin, chip, offset));
            }
            (_red, _green, _blue) = (lines[0], lines[1], lines[2]);
            led = true;
            _greenOnMs = GreenOnMs(options.GreenInMix);
            if (_greenOnMs < GreenPeriodMs)
            {
                _dimThread = new Thread(DimGreen) { IsBackground = true, Name = "gpio-led" };
                _dimThread.Start();
            }
            parts.Add($"LED an {string.Join(", ", where)}");
        }
        catch (GpioException ex)
        {
            lines.ForEach(l => l.Dispose());
            logger.LogWarning("Status-LED nicht verfügbar: {Message}", ex.Message);
            parts.Add($"LED nicht verfügbar: {ex.Message}");
        }

        var button = false;
        try
        {
            var (chip, offset) = GpioPinResolver.Resolve(options.Button, chips, LineNames);
            _button = TryButton(chip, offset);
            _buttonChanged = buttonChanged;
            _thread = new Thread(ReadButton) { IsBackground = true, Name = "gpio-taster" };
            _thread.Start();
            button = true;
            parts.Add($"Taster an {Where(options.Button, chip, offset)}");
        }
        catch (GpioException ex)
        {
            _button?.Dispose();
            _button = null;
            logger.LogWarning("Taster nicht verfügbar: {Message}", ex.Message);
            parts.Add($"Taster nicht verfügbar: {ex.Message}");
        }

        var description = string.Join("; ", parts);
        logger.LogInformation("Status-LED und Taster: {Description}", description);
        return new PanelHardwareStatus(led, button, description);
    }

    /// <summary>Mit Entprellung durch den Kernel; kennt er sie für diesen Pin nicht, ohne.</summary>
    private GpioLine TryButton(GpioChipInfo chip, int offset)
    {
        try
        {
            return GpioLine.Button(chip, offset, Consumer, Debounce);
        }
        catch (GpioException ex) when (ex.Errno == EINVAL)
        {
            logger.LogInformation("Taster: Entprellung durch den Kernel nicht möglich, ohne weiter");
            return GpioLine.Button(chip, offset, Consumer, TimeSpan.Zero);
        }
    }

    public void SetLed(LedColor color)
    {
        lock (_ledGate)
        {
            if (_red is null || _green is null || _blue is null)
            {
                return;
            }
            _red.Set(color.HasFlag(LedColor.Red));
            _blue.Set(color.HasFlag(LedColor.Blue));
            _dimming = _dimThread is not null && IsMix(color);
            if (_dimming)
            {
                _dimWake.Set();
            }
            else
            {
                _green.Set(color.HasFlag(LedColor.Green));
            }
        }
    }

    /// <summary>Grün zusammen mit Rot oder Blau: dann wird Grün getaktet.</summary>
    internal static bool IsMix(LedColor color) =>
        color.HasFlag(LedColor.Green) && (color.HasFlag(LedColor.Red) || color.HasFlag(LedColor.Blue));

    /// <summary>Millisekunden „an“ je Periode, mindestens 1; die volle Periode heißt: nicht takten.</summary>
    internal static int GreenOnMs(double share) =>
        share >= 1 ? GreenPeriodMs : Math.Clamp((int)Math.Round(share * GreenPeriodMs), 1, GreenPeriodMs - 1);

    private void DimGreen()
    {
        var off = GreenPeriodMs - _greenOnMs;
        while (!_stopping)
        {
            if (!_dimming)
            {
                _dimWake.Wait(PollTimeoutMs);
                _dimWake.Reset();
                continue;
            }
            // Unter der Sperre und nur, solange noch getaktet wird: SetLed setzt Grün danach selbst
            lock (_ledGate)
            {
                if (_dimming && _green is not null)
                {
                    _green.Set(true);
                }
            }
            Thread.Sleep(_greenOnMs);
            lock (_ledGate)
            {
                if (_dimming && _green is not null)
                {
                    _green.Set(false);
                }
            }
            Thread.Sleep(off);
        }
    }

    public void Close()
    {
        _stopping = true;
        _dimWake.Set();
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        _dimThread?.Join(TimeSpan.FromSeconds(2));
        _dimThread = null;
        _button?.Dispose();
        _button = null;
        lock (_ledGate)
        {
            _red?.Dispose();
            _green?.Dispose();
            _blue?.Dispose();
            _red = _green = _blue = null;
        }
    }

    private void ReadButton()
    {
        var line = _button!;
        var pressed = false;
        try
        {
            // Beim Start gedrückt: zählt erst nach dem Loslassen und erneuten Drücken
            pressed = line.Get();
        }
        catch (GpioException ex)
        {
            logger.LogWarning("Taster: {Message}", ex.Message);
        }

        Span<PollFd> fds = stackalloc PollFd[1];
        Span<byte> events = stackalloc byte[LineEventSize * 16];
        while (!_stopping)
        {
            fds[0] = new PollFd { Fd = line.Fd, Events = POLLIN };
            var ready = poll(fds, 1, PollTimeoutMs);
            if (ready < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno != EINTR)
                {
                    logger.LogWarning("Taster: poll {Error}", Describe(errno));
                    Thread.Sleep(1000);
                }
                continue;
            }
            if (ready == 0)
            {
                continue;
            }
            if ((fds[0].Revents & (POLLERR | POLLHUP | POLLNVAL)) != 0)
            {
                if (!_stopping)
                {
                    logger.LogWarning("Taster: Leitung geschlossen, Taster aus");
                }
                return;
            }

            // Flanken nur abholen; maßgeblich ist der (entprellte) Pegel danach
            read(line.Fd, events, events.Length);
            bool now;
            try
            {
                now = line.Get();
            }
            catch (GpioException ex)
            {
                logger.LogWarning("Taster: {Message}", ex.Message);
                continue;
            }
            if (now == pressed)
            {
                continue;
            }
            pressed = now;
            try
            {
                _buttonChanged?.Invoke(pressed);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Taster: Fehler bei der Auswertung");
            }
        }
    }
}
