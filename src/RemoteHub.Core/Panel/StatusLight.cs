using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Panel;

/// <summary>
/// Status-LED und Taster am Gehäuse. Sammelt Start, Szenen, Befehle, Koppeln und Netzwerk in <see cref="StatusLightModel"/>
/// und schaltet die LED, sobald sich die Farbe ändert. Der Taster koppelt (kurz; ein weiterer kurzer Druck bricht ab)
/// oder startet den Pi neu (lang).
/// </summary>
public sealed class StatusLight(
    IPanelHardware hardware,
    IOptions<PanelOptions> options,
    DeviceManager devices,
    SceneRunner scenes,
    RebootTrigger reboot,
    IHostApplicationLifetime lifetime,
    ILogger<StatusLight> logger) : IHostedService
{
    /// <summary>Kommt der Neustart in dieser Zeit nicht, war er nicht eingerichtet: wieder normal anzeigen.</summary>
    private static readonly TimeSpan RebootTimeout = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly StatusLightModel _model = new(options.Value);
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly long _origin = Stopwatch.GetTimestamp();
    private PanelHardwareStatus _hardware = PanelHardwareStatus.None("nicht gestartet");
    private Task? _loop;
    private Timer? _networkTimer;
    private CancellationTokenRegistration _started;
    private volatile string _state = "startet";
    private volatile LedColor _shown;
    private bool _ledFailed;
    private CancellationTokenSource? _buttonPairing;

    public PanelInfo Info => new(_hardware.Led, _hardware.Button, _hardware.Description, _shown, _state);

    private TimeSpan Now => Stopwatch.GetElapsedTime(_origin);

    /// <summary>
    /// Öffnet LED und Taster und zeigt „startet“. <c>Program.cs</c> ruft das vor dem Laden der Datenbank auf, damit die
    /// LED möglichst früh blinkt; ein weiterer Aufruf hat keine Wirkung.
    /// </summary>
    public void Begin()
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                return;
            }
            _model.Starting(Now);
            _hardware = options.Value.Enabled
                ? OpenHardware()
                : PanelHardwareStatus.None($"abgeschaltet ({PanelOptions.Section}:{nameof(PanelOptions.Enabled)})");
            _loop = Task.Run(() => RunAsync(_stop.Token));
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Begin();
        devices.Activity += OnActivity;
        scenes.StatusChanged += OnSceneStatus;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _networkTimer = new Timer(_ => CheckNetwork(), null, TimeSpan.Zero, options.Value.NetworkCheckInterval);
        _started = lifetime.ApplicationStarted.Register(() => Update(m => m.Ready(Now)));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        devices.Activity -= OnActivity;
        scenes.StatusChanged -= OnSceneStatus;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        await _started.DisposeAsync();
        if (_networkTimer is not null)
        {
            await _networkTimer.DisposeAsync();
        }
        await _stop.CancelAsync();
        if (_loop is not null)
        {
            await _loop.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        try
        {
            hardware.SetLed(LedColor.Off);
            hardware.Close();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Status-LED: Fehler beim Beenden");
        }
    }

    private PanelHardwareStatus OpenHardware()
    {
        try
        {
            return hardware.Open(options.Value, OnButton);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Status-LED und Taster konnten nicht geöffnet werden");
            return PanelHardwareStatus.None($"Fehler: {ex.Message}");
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var first = true;
        try
        {
            while (true)
            {
                LedState led;
                lock (_gate)
                {
                    led = _model.Evaluate(Now);
                }
                _state = led.State;
                if (first || led.Color != _shown)
                {
                    first = false;
                    _shown = led.Color;
                    SetLed(led.Color);
                }
                var wait = led.Next is { } next ? TimeSpan.FromTicks(Math.Max(next.Ticks, TimeSpan.TicksPerMillisecond)) : Timeout.InfiniteTimeSpan;
                await _signal.WaitAsync(wait, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private void SetLed(LedColor color)
    {
        try
        {
            hardware.SetLed(color);
            _ledFailed = false;
        }
        catch (Exception ex)
        {
            // Nur einmal melden, die LED schaltet bei jeder Änderung neu
            if (!_ledFailed)
            {
                _ledFailed = true;
                logger.LogWarning(ex, "Status-LED lässt sich nicht schalten");
            }
        }
    }

    private void Update(Action<StatusLightModel> change)
    {
        lock (_gate)
        {
            change(_model);
        }
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Schon angestoßen
        }
    }

    private void OnActivity(DeviceActivity activity) => Update(m => m.Activity(activity.Kind, Now));

    private void OnSceneStatus(SceneStatus status) => Update(m => m.Scene(status.Running, status.HasErrors, Now));

    private void OnNetworkChanged(object? sender, EventArgs e) => CheckNetwork();

    private void CheckNetwork()
    {
        bool available;
        try
        {
            available = HasNetwork();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Netzwerkprüfung fehlgeschlagen");
            return;
        }
        Update(m => m.Network(available, Now));
    }

    /// <summary>Eine Schnittstelle außer Loopback ist verbunden und hat eine IPv4- oder globale IPv6-Adresse.</summary>
    private static bool HasNetwork() => NetworkInterface.GetAllNetworkInterfaces().Any(n =>
        n.NetworkInterfaceType != NetworkInterfaceType.Loopback
        // WLAN meldet je nach Treiber „unknown“ statt „up“; „dormant“ heißt: noch nicht angemeldet
        && n.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown
        && n.GetIPProperties().UnicastAddresses.Any(a =>
            a.Address.AddressFamily == AddressFamily.InterNetwork && !IsLinkLocalV4(a.Address.GetAddressBytes())
            || a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal));

    private static bool IsLinkLocalV4(byte[] address) => address[0] == 169 && address[1] == 254;

    private void OnButton(bool pressed)
    {
        var action = ButtonAction.None;
        Update(m =>
        {
            if (pressed)
            {
                m.ButtonPressed(Now);
            }
            else
            {
                action = m.ButtonReleased(Now);
            }
        });
        switch (action)
        {
            case ButtonAction.Short:
                _ = ShortPressAsync();
                break;
            case ButtonAction.Long:
                _ = RebootAsync();
                break;
        }
    }

    /// <summary>Koppeln starten oder, wenn der Taster es gestartet hat, abbrechen.</summary>
    private async Task ShortPressAsync()
    {
        var running = Volatile.Read(ref _buttonPairing);
        if (running is not null)
        {
            logger.LogInformation("Taster: Koppeln abgebrochen");
            try
            {
                await running.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // Gerade von selbst zu Ende gegangen
            }
            return;
        }
        await StartPairingAsync();
    }

    private async Task StartPairingAsync()
    {
        var type = options.Value.PairingDriver;
        var device = devices.Devices
            .OrderBy(d => d.Config.Id)
            .FirstOrDefault(d => string.Equals(d.Config.DriverType, type, StringComparison.OrdinalIgnoreCase));
        if (device is null)
        {
            logger.LogWarning("Taster: kein Gerät vom Typ {Type} zum Koppeln angelegt", type);
            Update(m => m.Error(Now));
            return;
        }
        bool pairing;
        lock (_gate)
        {
            pairing = _model.IsPairing;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        // Koppeln aus der Oberfläche bricht man dort ab (Dialog schließen); zwei Drücke kurz hintereinander starten es nur einmal
        if (pairing || Interlocked.CompareExchange(ref _buttonPairing, cts, null) is not null)
        {
            logger.LogInformation("Taster: Koppeln läuft schon");
            return;
        }

        logger.LogInformation("Taster: {Name} koppeln", device.Config.Name);
        try
        {
            var result = await device.StartPairingAsync(cts.Token);
            logger.LogInformation("Taster: {Name}: {Message}", device.Config.Name, result.Message);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Abgebrochen (zweiter Druck) oder der Dienst wird beendet; die LED geht ohne Fehler aus
        }
        catch (Exception ex)
        {
            // Die LED zeigt den Fehler schon (über die Meldung des Geräts)
            logger.LogWarning("Taster: Koppeln von {Name} fehlgeschlagen: {Message}", device.Config.Name, ex.Message);
        }
        finally
        {
            Interlocked.CompareExchange(ref _buttonPairing, null, cts);
        }
    }

    private async Task RebootAsync()
    {
        logger.LogWarning("Taster: lang gedrückt, Pi wird neu gestartet");
        Update(m => m.Rebooting(true));
        if (reboot.Request())
        {
            try
            {
                await Task.Delay(RebootTimeout, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                // Der Dienst wird beendet, der Neustart läuft
                return;
            }
            logger.LogError("Neustart nach {Seconds} s nicht erfolgt. Ist remotehub-reboot.path aktiv (install.sh)?", RebootTimeout.TotalSeconds);
        }
        Update(m =>
        {
            m.Rebooting(false);
            m.Error(Now);
        });
    }
}
