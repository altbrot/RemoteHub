using RemoteHub.Contracts;
using RemoteHub.Core.Data;

namespace RemoteHub.Core.Devices;

/// <summary>Konfiguration eines Geräts, wie sie in der Datenbank steht.</summary>
public sealed record DeviceConfig(
    int Id,
    string Name,
    string DriverType,
    IReadOnlyDictionary<string, string> Settings,
    int SortOrder)
{
    public static DeviceConfig From(DeviceEntity entity) =>
        new(entity.Id, entity.Name, entity.DriverType, new Dictionary<string, string>(entity.Settings), entity.SortOrder);
}

/// <summary>Was an einem Gerät passiert ist, z. B. für die Status-LED.</summary>
public enum DeviceActivityKind
{
    /// <summary>Befehl ausgeführt (Ein/Aus, Eingang, Lautstärke, Befehl, Taste).</summary>
    CommandSucceeded,
    CommandFailed,
    PairingStarted,
    PairingSucceeded,
    PairingFailed,
    /// <summary>Kopplungsschritt beendet, ohne fertig zu sein: Das Gerät wartet auf einen Code, oder es wurde abgebrochen.</summary>
    PairingOpen,
}

public sealed record DeviceActivity(int DeviceId, DeviceActivityKind Kind);

/// <summary>
/// Ein Gerät mit seiner Treiberinstanz. Befehle laufen über eine Warteschlange, damit sich
/// Befehle an dasselbe Gerät nicht überlappen, und werden vorab gegen die Fähigkeiten geprüft.
/// </summary>
public sealed class ManagedDevice : IAsyncDisposable
{
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly Action _onChanged;
    private readonly Action<DeviceActivityKind> _onActivity;
    private volatile string? _error;

    internal ManagedDevice(DeviceConfig config, IDevice? instance, string? error, Action onChanged, Action<DeviceActivityKind>? onActivity = null)
    {
        Config = config;
        Instance = instance;
        _error = error;
        _onChanged = onChanged;
        _onActivity = onActivity ?? (_ => { });
        if (instance is not null)
        {
            instance.Changed += OnInstanceChanged;
        }
    }

    /// <summary>Wird ersetzt, wenn der Treiber selbst Einstellungen speichert (<see cref="DeviceContext.SaveSettings"/>).</summary>
    public DeviceConfig Config { get; internal set; }

    /// <summary>Fehlt, wenn der Treiber nicht vorhanden ist oder das Gerät nicht starten konnte.</summary>
    public IDevice? Instance { get; }

    public string? Error => _error;

    public DeviceCapabilities Capabilities => Instance?.Capabilities ?? DeviceCapabilities.None;

    public DeviceState State => Instance?.State ?? DeviceState.Initial;

    internal async Task StartAsync(CancellationToken ct)
    {
        if (Instance is null)
        {
            return;
        }
        try
        {
            await Instance.StartAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _error = $"Start fehlgeschlagen: {ex.Message}";
            _onChanged();
            throw;
        }
    }

    public Task<DeviceState> SetPowerAsync(bool on, CancellationToken ct) => RunAsync(device =>
    {
        if (device.Capabilities.Power == PowerControl.None)
        {
            throw new NotSupportedException($"{Config.Name} lässt sich nicht ein- oder ausschalten");
        }
        return device.SetPowerAsync(on, ct);
    }, ct, reportActivity: true);

    public Task<DeviceState> SetInputAsync(string input, CancellationToken ct) => RunAsync(device =>
    {
        var inputs = device.Capabilities.Inputs;
        if (inputs.Count == 0)
        {
            throw new NotSupportedException($"{Config.Name} hat keine wählbaren Eingänge");
        }
        var match = inputs.FirstOrDefault(i => string.Equals(i.Id, input, StringComparison.OrdinalIgnoreCase))
            ?? throw new ValidationException("Input", $"Unbekannter Eingang '{input}'. Möglich: {string.Join(", ", inputs.Select(i => i.Id))}");
        return device.SetInputAsync(match.Id, ct);
    }, ct, reportActivity: true);

    public Task<DeviceState> SetVolumeAsync(decimal volume, CancellationToken ct) => RunAsync(device =>
    {
        var range = device.Capabilities.Volume
            ?? throw new NotSupportedException($"{Config.Name} hat keine einstellbare Lautstärke");
        return device.SetVolumeAsync(ClampToRange(range, volume), ct);
    }, ct, reportActivity: true);

    public Task<DeviceState> SendCommandAsync(string command, CancellationToken ct) => RunAsync(device =>
    {
        var commands = device.Capabilities.Commands;
        var match = commands.FirstOrDefault(c => string.Equals(c.Id, command, StringComparison.OrdinalIgnoreCase))
            ?? throw new ValidationException("Command", $"Unbekannter Befehl '{command}'");
        return device.SendCommandAsync(match.Id, ct);
    }, ct, reportActivity: true);

    /// <summary>Taste einer Tastatur, z. B. von einer Fernbedienung durchgereicht (<see cref="DeviceCapabilities.Keyboard"/>).</summary>
    public Task<DeviceState> SendKeyAsync(ushort usage, KeyboardModifiers modifiers, CancellationToken ct) => RunAsync(device =>
        device is IKeyboardDevice keyboard && device.Capabilities.Keyboard
            ? keyboard.SendKeyAsync(usage, modifiers, ct)
            : throw new NotSupportedException($"{Config.Name} nimmt keine Tastatureingaben an"), ct, reportActivity: true);

    public Task<PairingResult> StartPairingAsync(CancellationToken ct) => RunPairingAsync(device => device.StartPairingAsync(ct), ct);

    public Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ValidationException("Code", "Code fehlt");
        }
        return RunPairingAsync(device => device.CompletePairingAsync(code.Trim(), ct), ct);
    }

    public Task<DeviceState> UnpairAsync(CancellationToken ct) => RunAsync(device =>
    {
        if (device is not IUnpairableDevice unpairable || !device.Capabilities.CanUnpair)
        {
            throw new NotSupportedException($"Die Kopplung von {Config.Name} lässt sich nicht aufheben");
        }
        return unpairable.UnpairAsync(ct);
    }, ct);

    private async Task<PairingResult> RunPairingAsync(Func<IPairableDevice, Task<PairingResult>> operation, CancellationToken ct)
    {
        PairingResult? result = null;
        await RunAsync(async device =>
        {
            if (device is not IPairableDevice pairable || device.Capabilities.Pairing == PairingKind.None)
            {
                throw new NotSupportedException($"{Config.Name} muss nicht gekoppelt werden");
            }
            _onActivity(DeviceActivityKind.PairingStarted);
            try
            {
                result = await operation(pairable);
            }
            catch (OperationCanceledException)
            {
                _onActivity(DeviceActivityKind.PairingOpen);
                throw;
            }
            catch (Exception)
            {
                _onActivity(DeviceActivityKind.PairingFailed);
                throw;
            }
            _onActivity(result.Completed ? DeviceActivityKind.PairingSucceeded : DeviceActivityKind.PairingOpen);
        }, ct);
        return result!;
    }

    /// <summary>Prüft den Bereich und rundet auf die Schrittweite des Geräts.</summary>
    public static decimal ClampToRange(VolumeRange range, decimal volume)
    {
        if (volume < range.Min || volume > range.Max)
        {
            throw new ValidationException("Volume", $"Lautstärke muss zwischen {range.Min} und {range.Max} liegen");
        }
        if (range.Step <= 0)
        {
            return volume;
        }
        var steps = Math.Round((volume - range.Min) / range.Step, MidpointRounding.AwayFromZero);
        return WithoutTrailingZeros(Math.Min(range.Max, range.Min + steps * range.Step));
    }

    /// <summary>25,0 → 25, damit die API keine überflüssigen Nachkommastellen ausgibt.</summary>
    private static decimal WithoutTrailingZeros(decimal value) => value / 1.0000000000000000000000000000m;

    /// <param name="reportActivity">Erfolg oder Fehler als <see cref="DeviceActivityKind.CommandSucceeded"/> bzw. <see cref="DeviceActivityKind.CommandFailed"/> melden.</param>
    private async Task<DeviceState> RunAsync(Func<IDevice, Task> operation, CancellationToken ct, bool reportActivity = false)
    {
        try
        {
            var device = Instance ?? throw new DeviceUnavailableException($"{Config.Name}: {Error ?? "kein Treiber"}");
            await _queue.WaitAsync(ct);
            try
            {
                await operation(device);
            }
            catch (Exception ex) when (ex is not (ValidationException or NotSupportedException or DeviceUnavailableException or OperationCanceledException))
            {
                // Fehler aus dem Treiber (Netzwerk, Zeitüberschreitung …) einheitlich melden
                throw new DeviceUnavailableException($"{Config.Name}: {ex.Message}", ex);
            }
            finally
            {
                _queue.Release();
            }
            if (reportActivity)
            {
                _onActivity(DeviceActivityKind.CommandSucceeded);
            }
            return device.State;
        }
        catch (Exception ex) when (reportActivity && ex is not OperationCanceledException)
        {
            _onActivity(DeviceActivityKind.CommandFailed);
            throw;
        }
    }

    private void OnInstanceChanged(object? sender, EventArgs e) => _onChanged();

    public async ValueTask DisposeAsync()
    {
        if (Instance is null)
        {
            return;
        }
        Instance.Changed -= OnInstanceChanged;
        // Laufenden Befehl kurz abwarten, dann trotzdem beenden
        var acquired = await _queue.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Instance.DisposeAsync();
        }
        finally
        {
            if (acquired)
            {
                _queue.Release();
            }
        }
    }
}
