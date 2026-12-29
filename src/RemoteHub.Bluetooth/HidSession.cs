namespace RemoteHub.Bluetooth;

/// <summary>
/// Eine HID-Verbindung zu einem Host (z. B. der Shield): Steuerkanal (PSM 17) und Interrupt-Kanal (PSM 19).
/// Ein eigener Thread beantwortet Anfragen im Steuerkanal und merkt, wenn der Host trennt.
/// </summary>
internal sealed class HidSession
{
    private readonly L2capSocket _control;
    private readonly L2capSocket _interrupt;
    private readonly Action<string> _log;
    private int _closed;

    public HidSession(string address, L2capSocket control, L2capSocket interrupt, Action<string> log)
    {
        Address = address;
        _control = control;
        _interrupt = interrupt;
        _log = log;
    }

    public string Address { get; }

    public HidState State { get; } = new();

    public bool IsOpen => Volatile.Read(ref _closed) == 0;

    /// <summary>Verbindung beendet; Grund als Text.</summary>
    public event Action<HidSession, string>? Closed;

    /// <summary>Der Host hat die Kopplung aufgehoben (Virtual Cable Unplug).</summary>
    public event Action<HidSession>? Unplugged;

    public void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "HID " + Address };
        thread.Start();
    }

    /// <summary>Eingabe-Report über den Interrupt-Kanal.</summary>
    public void SendInput(ReadOnlySpan<byte> packet) => _interrupt.Send(packet);

    public void SendControl(ReadOnlySpan<byte> packet) => _control.Send(packet);

    public void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }
        _control.Dispose();
        _interrupt.Dispose();
        Closed?.Invoke(this, reason);
    }

    private void Run()
    {
        var buffer = new byte[1024];
        var sockets = new[] { _control, _interrupt };
        try
        {
            while (IsOpen)
            {
                var ready = L2capSocket.WaitAny(sockets, 1000);
                if (ready[0])
                {
                    var length = _control.Receive(buffer);
                    if (length == 0)
                    {
                        Close("Host hat den Steuerkanal geschlossen");
                        return;
                    }
                    if (length > 0)
                    {
                        HandleControl(buffer.AsSpan(0, length));
                    }
                }
                if (ready[1])
                {
                    // Vom Host kommen hier nur Ausgabe-Reports (LEDs); gelesen wird, um das Trennen zu bemerken
                    var length = _interrupt.Receive(buffer);
                    if (length == 0)
                    {
                        Close("Host hat den Interrupt-Kanal geschlossen");
                        return;
                    }
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Close() von außen
        }
        catch (Exception ex)
        {
            Close($"Fehler: {ex.Message}");
        }
    }

    private void HandleControl(ReadOnlySpan<byte> message)
    {
        var action = HidProtocol.HandleControl(message, State, out var reply);
        _log($"Steuerkanal von {Address}: {Convert.ToHexString(message)}{(reply is null ? "" : $" → {Convert.ToHexString(reply)}")}");
        if (reply is not null)
        {
            _control.Send(reply);
        }
        if (action == HidProtocol.ControlAction.Unplug)
        {
            Unplugged?.Invoke(this);
            Close("Host hat die Kopplung aufgehoben");
        }
    }
}
