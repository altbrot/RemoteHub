using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Input;

/// <summary>
/// Fernbedienungen über evdev (<c>/dev/input/eventN</c>). Ein eigener Thread sucht alle
/// <see cref="RemoteOptions.ScanInterval"/> im Sysfs nach Geräten, öffnet die der aktiven Fernbedienungen, belegt sie
/// exklusiv (<c>EVIOCGRAB</c>, sonst tippt eine Fernbedienung mit Tastatur auch in die Konsole) und liest sie mit
/// <c>poll()</c>. Abgezogene Geräte meldet <c>poll()</c> sofort, angesteckte findet die nächste Suche.
/// Zugriff braucht die Gruppe <c>input</c> (Dienstbenutzer, <c>install.sh</c>).
/// <para>
/// System-Tasten (Power, Sleep, Wake), die der Kernel sofort wieder loslässt (<see cref="HidReportDescriptor"/>), bekommen
/// ihr Loslassen aus den Rohdaten (<c>/dev/hidrawN</c>, Zugriff über die udev-Regel), sonst gäbe es bei ihnen keinen
/// langen Druck. Ohne Zugriff bleibt es beim Loslassen des Kernels.
/// </para>
/// </summary>
public sealed class EvdevInputSource : IInputSource, IDisposable
{
    public const string DefaultSysRoot = "/sys/class/input";
    public const string DefaultDevRoot = "/dev/input";
    public const string DefaultHidRawRoot = "/dev";
    private const int PollTimeoutMs = 250;
    private const int ReadEvents = 64;
    private const int MaxHidReport = 256;

    private readonly string _sysRoot;
    private readonly string _devRoot;
    private readonly string _hidRawRoot;
    private readonly TimeSpan _scanInterval;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private IReadOnlySet<string> _wanted = new HashSet<string>();
    private volatile bool _wantedChanged;
    private volatile IReadOnlyList<InputDeviceInfo> _devices = [];
    private volatile IReadOnlyDictionary<string, string> _errors = new Dictionary<string, string>();
    private Thread? _thread;
    private volatile bool _stopping;

    // Nur im Lese-Thread
    private readonly Dictionary<string, OpenNode> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _openErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HidRawNode> _hidRaw = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hidRawWarned = new(StringComparer.Ordinal);
    private readonly List<RawInputEvent> _events = [];
    private readonly byte[] _buffer = new byte[ReadEvents * InputEventParser.EventSize];
    private readonly byte[] _report = new byte[MaxHidReport];
    private EvdevNative.PollFd[] _pollFds = [];
    private bool _rescanNow;

    public EvdevInputSource(IOptions<RemoteOptions> options, ILogger<EvdevInputSource> logger)
        : this(DefaultSysRoot, DefaultDevRoot, DefaultHidRawRoot, options.Value.ScanInterval, logger)
    {
    }

    internal EvdevInputSource(string sysRoot, string devRoot, string hidRawRoot, TimeSpan scanInterval, ILogger logger)
    {
        _sysRoot = sysRoot;
        _devRoot = devRoot;
        _hidRawRoot = hidRawRoot;
        _scanInterval = scanInterval;
        _logger = logger;
    }

    public IReadOnlyList<InputDeviceInfo> Devices => _devices;

    public IReadOnlyDictionary<string, string> Errors => _errors;

    public event Action? Changed;

    public event Action<InputButtonEvent>? Button;

    public void SetActive(IReadOnlySet<string> identities)
    {
        lock (_gate)
        {
            _wanted = identities.ToHashSet();
        }
        _wantedChanged = true;
    }

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }
        if (!OperatingSystem.IsLinux() || !Directory.Exists(_sysRoot))
        {
            _logger.LogInformation("Keine Eingabegeräte ({SysRoot} fehlt), Fernbedienungen über evdev aus", _sysRoot);
            return;
        }
        _stopping = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "evdev" };
        _thread.Start();
    }

    public void Stop()
    {
        _stopping = true;
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    public void Dispose() => Stop();

    private void Run()
    {
        long nextScan = 0;
        try
        {
            while (!_stopping)
            {
                try
                {
                    var now = Environment.TickCount64;
                    if (_wantedChanged || _rescanNow || now >= nextScan)
                    {
                        _wantedChanged = false;
                        _rescanNow = false;
                        Update();
                        nextScan = now + (long)_scanInterval.TotalMilliseconds;
                    }
                    PollOnce();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Fehler beim Lesen der Fernbedienungen");
                    Thread.Sleep(1000);
                }
            }
        }
        finally
        {
            foreach (var node in _open.Values.ToList())
            {
                Close(node, null);
            }
        }
    }

    /// <summary>Geräte suchen, gewünschte öffnen, übrige schließen; Änderungen melden.</summary>
    private void Update()
    {
        var changed = false;
        var scanned = SysfsInputScanner.Scan(_sysRoot, _devRoot);
        if (!scanned.SequenceEqual(_devices))
        {
            _devices = scanned;
            changed = true;
        }

        IReadOnlySet<string> wanted;
        lock (_gate)
        {
            wanted = _wanted;
        }
        var desired = scanned
            .Where(d => RemoteGrouping.IsRemoteBus(d.Bus) && wanted.Contains(RemoteGrouping.Identity(d)))
            .ToDictionary(d => d.Node, StringComparer.Ordinal);

        foreach (var node in _open.Values.Where(n => !desired.TryGetValue(n.Device.Node, out var d) || d != n.Device).ToList())
        {
            Close(node, "freigegeben");
        }
        foreach (var node in _openErrors.Keys.Where(n => !desired.ContainsKey(n)).ToList())
        {
            _openErrors.Remove(node);
        }
        foreach (var device in desired.Values.Where(d => !_open.ContainsKey(d.Node)))
        {
            TryOpen(device);
        }
        foreach (var node in _open.Values.Where(n => n.HidRaw is null && n.Descriptor is { AutoReleased.Count: > 0 }))
        {
            TryOpenHidRaw(node);
        }

        var errors = new Dictionary<string, string>();
        foreach (var (node, error) in _openErrors.Concat(_open.Values.Where(n => n.Error is not null).Select(n => KeyValuePair.Create(n.Device.Node, n.Error!))))
        {
            if (desired.TryGetValue(node, out var device))
            {
                var identity = RemoteGrouping.Identity(device);
                errors[identity] = errors.TryGetValue(identity, out var existing) ? $"{existing}; {error}" : error;
            }
        }
        if (!errors.OrderBy(e => e.Key).SequenceEqual(_errors.OrderBy(e => e.Key)))
        {
            _errors = errors;
            changed = true;
        }
        if (changed)
        {
            RaiseChanged();
        }
    }

    private void TryOpen(InputDeviceInfo device)
    {
        var fd = EvdevNative.open(device.Node, EvdevNative.O_RDONLY | EvdevNative.O_NONBLOCK | EvdevNative.O_CLOEXEC);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno == EvdevNative.ENOENT)
            {
                // Gerätedatei noch nicht da (udev) oder schon wieder weg
                return;
            }
            var message = errno == EvdevNative.EACCES
                ? $"{device.Node}: keine Berechtigung (Dienstbenutzer in der Gruppe input?)"
                : $"{device.Node}: {EvdevNative.Describe(errno)}";
            if (_openErrors.GetValueOrDefault(device.Node) != message)
            {
                _logger.LogWarning("Fernbedienung {Name}: {Message}", device.Name, message);
            }
            _openErrors[device.Node] = message;
            return;
        }
        _openErrors.Remove(device.Node);

        string? error = null;
        if (EvdevNative.ioctl(fd, EvdevNative.EVIOCGRAB, 1) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            error = errno == EvdevNative.EBUSY
                ? $"{device.Node}: von einem anderen Programm exklusiv belegt"
                : $"{device.Node}: nicht exklusiv belegbar: {EvdevNative.Describe(errno)}";
            _logger.LogWarning("Fernbedienung {Name}: {Message}", device.Name, error);
        }
        _open[device.Node] = new OpenNode(
            fd, device, RemoteGrouping.Identity(device), error, SysfsHidDevice.ReadDescriptor(_sysRoot, device.Node));
        _logger.LogInformation("Fernbedienung {Name}: {Node} geöffnet{Grab}", device.Name, device.Node, error is null ? " und exklusiv belegt" : "");
    }

    /// <summary>Rohdaten für das echte Loslassen; scheitert das, versucht es die nächste Suche wieder.</summary>
    private void TryOpenHidRaw(OpenNode node)
    {
        if (SysfsHidDevice.FindHidRaw(_sysRoot, node.Device.Node) is not { } name)
        {
            return;
        }
        if (!_hidRaw.TryGetValue(name, out var raw))
        {
            var path = Path.Combine(_hidRawRoot, name);
            var fd = EvdevNative.open(path, EvdevNative.O_RDONLY | EvdevNative.O_NONBLOCK | EvdevNative.O_CLOEXEC);
            if (fd < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno != EvdevNative.ENOENT && _hidRawWarned.Add(name))
                {
                    _logger.LogWarning(
                        "Fernbedienung {Name}: {Path} nicht lesbar ({Error}), Power- und Sleep-Taste ohne langen Druck. Abhilfe: install.sh erneut ausführen (udev-Regel)",
                        node.Device.Name, path, EvdevNative.Describe(errno));
                }
                return;
            }
            _hidRawWarned.Remove(name);
            raw = new HidRawNode(fd, name, node.Descriptor!);
            _hidRaw[name] = raw;
            _logger.LogInformation("Fernbedienung {Name}: Loslassen der System-Tasten aus {Path}", node.Device.Name, path);
        }
        node.HidRaw = raw;
    }

    private void CloseHidRaw(HidRawNode raw)
    {
        _hidRaw.Remove(raw.Name);
        EvdevNative.close(raw.Fd);
        foreach (var node in _open.Values.Where(n => n.HidRaw == raw))
        {
            node.HidRaw = null;
        }
    }

    private void Close(OpenNode node, string? reason)
    {
        _open.Remove(node.Device.Node);
        if (node.HidRaw is { } raw)
        {
            raw.Held.RemoveWhere(h => h.Node == node);
            if (!_open.Values.Any(n => n.HidRaw == raw))
            {
                CloseHidRaw(raw);
            }
        }
        EvdevNative.ioctl(node.Fd, EvdevNative.EVIOCGRAB, 0);
        EvdevNative.close(node.Fd);
        if (reason is not null)
        {
            _logger.LogInformation("Fernbedienung {Name}: {Node} {Reason}", node.Device.Name, node.Device.Node, reason);
        }
    }

    private void PollOnce()
    {
        var nodes = _open.Values.ToArray();
        var raws = _hidRaw.Values.ToArray();
        var count = nodes.Length + raws.Length;
        if (_pollFds.Length < count)
        {
            _pollFds = new EvdevNative.PollFd[count];
        }
        for (var i = 0; i < nodes.Length; i++)
        {
            _pollFds[i] = new EvdevNative.PollFd { Fd = nodes[i].Fd, Events = EvdevNative.POLLIN };
        }
        for (var i = 0; i < raws.Length; i++)
        {
            _pollFds[nodes.Length + i] = new EvdevNative.PollFd { Fd = raws[i].Fd, Events = EvdevNative.POLLIN };
        }
        var ready = EvdevNative.poll(_pollFds.AsSpan(0, count), (nuint)count, PollTimeoutMs);
        if (ready <= 0)
        {
            return;
        }
        for (var i = 0; i < nodes.Length; i++)
        {
            var revents = _pollFds[i].Revents;
            if ((revents & EvdevNative.POLLIN) != 0)
            {
                Drain(nodes[i]);
            }
            if ((revents & (EvdevNative.POLLERR | EvdevNative.POLLHUP | EvdevNative.POLLNVAL)) != 0 && _open.ContainsKey(nodes[i].Device.Node))
            {
                Disconnected(nodes[i]);
            }
        }
        // Nach den Tasten, damit das Loslassen nicht vor dem Drücken kommt. Wer oben schon geschlossen wurde, fällt weg.
        for (var i = 0; i < raws.Length; i++)
        {
            if (_pollFds[nodes.Length + i].Revents != 0 && _hidRaw.GetValueOrDefault(raws[i].Name) == raws[i])
            {
                DrainHidRaw(raws[i]);
            }
        }
    }

    /// <summary>Jedes <c>read()</c> liefert einen Bericht. Es zählt der letzte, der etwas über Tasten sagt.</summary>
    private void DrainHidRaw(HidRawNode raw)
    {
        bool? released = null;
        while (true)
        {
            var read = EvdevNative.read(raw.Fd, _report, _report.Length);
            if (read > 0)
            {
                released = raw.Descriptor.IsRelease(_report.AsSpan(0, (int)read)) ?? released;
                continue;
            }
            if (read < 0 && Marshal.GetLastPInvokeError() is EvdevNative.EAGAIN or EvdevNative.EINTR)
            {
                break;
            }
            // Abgezogen; gehaltene Tasten lässt der Dienst los, sobald die Suche das Gerät nicht mehr findet
            CloseHidRaw(raw);
            return;
        }
        if (released != true || raw.Held.Count == 0)
        {
            return;
        }
        var held = raw.Held.ToArray();
        raw.Held.Clear();
        foreach (var (node, code) in held)
        {
            RaiseButton(node, code, InputButtonEvent.Released);
        }
    }

    private void Drain(OpenNode node)
    {
        while (true)
        {
            var read = EvdevNative.read(node.Fd, _buffer, _buffer.Length);
            if (read < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno is not (EvdevNative.EAGAIN or EvdevNative.EINTR))
                {
                    Disconnected(node);
                }
                return;
            }
            if (read == 0)
            {
                Disconnected(node);
                return;
            }
            _events.Clear();
            InputEventParser.Parse(_buffer.AsSpan(0, (int)read), IntPtr.Size, _events);
            foreach (var e in _events)
            {
                Dispatch(node, e);
            }
            if (read < _buffer.Length)
            {
                return;
            }
        }
    }

    private void Dispatch(OpenNode node, RawInputEvent e)
    {
        switch (e.Type)
        {
            case InputEventParser.EvMsc when e.Code == InputEventParser.MscScan:
                node.Scan = unchecked((uint)e.Value);
                break;
            case InputEventParser.EvKey:
                if (node.HidRaw is { } raw)
                {
                    if (e.Value == InputButtonEvent.Pressed && node.Scan is { } scan && raw.Descriptor.AutoReleased.Contains(scan))
                    {
                        raw.Held.Add((node, e.Code));
                    }
                    else if (e.Value == InputButtonEvent.Released && raw.Held.Contains((node, e.Code)))
                    {
                        // Vom Kernel erzeugt, das echte Loslassen meldet DrainHidRaw
                        break;
                    }
                }
                RaiseButton(node, e.Code, e.Value);
                break;
            case InputEventParser.EvSyn when e.Code is InputEventParser.SynReport or InputEventParser.SynDropped:
                node.Scan = null;
                break;
        }
    }

    private void RaiseButton(OpenNode node, int code, int value)
    {
        try
        {
            Button?.Invoke(new InputButtonEvent(node.Identity, node.Device.Node, code, node.Scan, value));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Taste {Code} konnte nicht verarbeitet werden", code);
        }
    }

    /// <summary>Abgezogen: schließen und gleich neu suchen, damit die Oberfläche es sofort sieht.</summary>
    private void Disconnected(OpenNode node)
    {
        Close(node, "getrennt");
        _rescanNow = true;
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Änderung der Eingabegeräte konnte nicht gemeldet werden");
        }
    }

    private sealed class OpenNode(int fd, InputDeviceInfo device, string identity, string? error, HidReportDescriptor? descriptor)
    {
        public int Fd { get; } = fd;

        public InputDeviceInfo Device { get; } = device;

        public string Identity { get; } = identity;

        /// <summary>Geöffnet, aber nicht exklusiv belegt.</summary>
        public string? Error { get; } = error;

        public HidReportDescriptor? Descriptor { get; } = descriptor;

        /// <summary>Nur bei System-Tasten, die der Kernel sofort loslässt.</summary>
        public HidRawNode? HidRaw { get; set; }

        /// <summary>Scancode aus dem laufenden Ereignisblock (bis SYN_REPORT).</summary>
        public uint? Scan { get; set; }
    }

    /// <summary>Rohdaten eines HID-Geräts, gemeinsam für seine Eingabegeräte.</summary>
    private sealed class HidRawNode(int fd, string name, HidReportDescriptor descriptor)
    {
        public int Fd { get; } = fd;

        public string Name { get; } = name;

        public HidReportDescriptor Descriptor { get; } = descriptor;

        /// <summary>Gedrückte Tasten, deren echtes Loslassen noch aussteht.</summary>
        public HashSet<(OpenNode Node, int Code)> Held { get; } = [];
    }
}
