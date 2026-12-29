using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Ir;

namespace RemoteHub.Drivers.Ir;

/// <summary>Angelernte Codes eines IR-Geräts lesen und ändern (für die Oberfläche).</summary>
public interface IIrCodeDevice
{
    IReadOnlyList<IrCommandCode> Codes { get; }

    /// <summary>Ersetzt alle Codes; prüft Kennungen und Codes und speichert sie in der Datenbank.</summary>
    Task<IReadOnlyList<IrCommandCode>> SetCodesAsync(IReadOnlyList<IrCommandCode> codes, CancellationToken ct);

    /// <summary>„Hilfe“: vermuteten Zustand korrigieren, ohne etwas zu senden (wenn er nicht mehr stimmt).</summary>
    Task SetAssumedStateAsync(PowerState power, string? input, CancellationToken ct);
}

/// <summary>
/// IR-Gerät: Ein/Aus diskret (PowerOn/PowerOff) oder nur umschalten (Power), Eingänge (Input:…), Befehle. Der Zustand
/// ist vermutet und übersteht Neustarts (versteckte Einstellung). Wartezeiten liegen im Gerät: Szenen und
/// Fernbedienung rufen es nacheinander auf, das Gerät hält die Abstände selbst ein.
/// </summary>
internal sealed class IrDevice : DeviceBase, IIrCodeDevice
{
    private const int MaxCodes = 200;
    private const int MaxLabelLength = 50;
    private const int MaxRepeats = 10;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IIrTransceiver _transceiver;
    private readonly TimeSpan _powerOnDelay;
    private readonly TimeSpan _inputDelay;
    private readonly TimeSpan _keyDelay;
    private Dictionary<string, (IrCommandCode Entry, IrCode Code)> _codes;
    private DateTime _lastSend = DateTime.MinValue;

    public IrDevice(DeviceContext context, IIrTransceiver transceiver)
        : this(context, transceiver, LoadCodes(context, out var invalid), invalid)
    {
    }

    private IrDevice(DeviceContext context, IIrTransceiver transceiver, Dictionary<string, (IrCommandCode, IrCode)> codes, List<string> invalid)
        : base(context, BuildCapabilities(codes))
    {
        _transceiver = transceiver;
        _codes = codes;
        _powerOnDelay = Delay(context, IrDriver.PowerOnDelayKey, 3000);
        _inputDelay = Delay(context, IrDriver.InputDelayKey, 500);
        _keyDelay = Delay(context, IrDriver.KeyDelayKey, 250);
        if (invalid.Count > 0)
        {
            Logger.LogWarning("{Name}: ungültige IR-Codes ignoriert: {Codes}", Name, string.Join(", ", invalid));
        }
    }

    private static TimeSpan Delay(DeviceContext context, string key, int fallback) =>
        TimeSpan.FromMilliseconds(Math.Clamp(
            int.TryParse(context.Get(key), NumberStyles.Number, CultureInfo.InvariantCulture, out var ms) ? ms : fallback, 0, 60_000));

    public IReadOnlyList<IrCommandCode> Codes =>
        [.. _codes.Values.Select(c => c.Entry with { Description = c.Code.Describe() })];

    // ---------- Codes ----------

    private static Dictionary<string, (IrCommandCode, IrCode)> LoadCodes(DeviceContext context, out List<string> invalid)
    {
        invalid = [];
        var result = new Dictionary<string, (IrCommandCode, IrCode)>(StringComparer.Ordinal);
        if (context.Get(IrDriver.CodesKey) is not { } json)
        {
            return result;
        }
        List<IrCommandCode>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<IrCommandCode>>(json, Json);
        }
        catch (JsonException)
        {
            invalid.Add("(Liste nicht lesbar)");
            return result;
        }
        foreach (var entry in entries ?? [])
        {
            if (IrCode.TryParse(entry.Code, out var code, out _))
            {
                result[entry.Id] = (entry with { Description = null }, code);
            }
            else
            {
                invalid.Add(entry.Id);
            }
        }
        return result;
    }

    private static DeviceCapabilities BuildCapabilities(Dictionary<string, (IrCommandCode Entry, IrCode Code)> codes)
    {
        var power = codes.ContainsKey(IrCommandIds.PowerOn) && codes.ContainsKey(IrCommandIds.PowerOff) ? PowerControl.Discrete
            : codes.ContainsKey(IrCommandIds.Power) ? PowerControl.Toggle
            : PowerControl.None;
        var inputs = codes.Values
            .Where(c => c.Entry.Id.StartsWith(IrCommandIds.InputPrefix, StringComparison.Ordinal))
            .Select(c => new DeviceInput(c.Entry.Id[IrCommandIds.InputPrefix.Length..], c.Entry.Label))
            .ToList();
        var commands = codes.Values
            .Where(c => c.Entry.Id is not (IrCommandIds.PowerOn or IrCommandIds.PowerOff)
                && !c.Entry.Id.StartsWith(IrCommandIds.InputPrefix, StringComparison.Ordinal))
            .Select(c => new DeviceCommand(c.Entry.Id, c.Entry.Label))
            .ToList();
        return new DeviceCapabilities(power, inputs, null, commands, ReportsState: false);
    }

    public async Task<IReadOnlyList<IrCommandCode>> SetCodesAsync(IReadOnlyList<IrCommandCode> codes, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var result = new Dictionary<string, (IrCommandCode, IrCode)>(StringComparer.Ordinal);
        if (codes.Count > MaxCodes)
        {
            errors["Codes"] = [$"Höchstens {MaxCodes} Codes"];
        }
        for (var i = 0; i < Math.Min(codes.Count, MaxCodes); i++)
        {
            var entry = codes[i];
            var field = $"Codes[{i}]";
            var id = entry.Id?.Trim() ?? "";
            var label = entry.Label?.Trim() ?? "";
            if (!ValidId(id))
            {
                errors[field] = [$"Ungültige Kennung '{entry.Id}'"];
            }
            else if (result.ContainsKey(id))
            {
                errors[field] = [$"„{label}“ ist doppelt angelernt"];
            }
            else if (label.Length is 0 or > MaxLabelLength)
            {
                errors[field] = [$"Name fehlt oder ist länger als {MaxLabelLength} Zeichen"];
            }
            else if (entry.Repeats is < 1 or > MaxRepeats)
            {
                errors[field] = [$"Wiederholungen zwischen 1 und {MaxRepeats}"];
            }
            else if (!IrCode.TryParse(entry.Code, out var code, out var error))
            {
                errors[field] = [error];
            }
            else
            {
                result[id] = (new IrCommandCode(id, label, code.ToString(), entry.Repeats), code);
            }
        }
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var json = JsonSerializer.Serialize(result.Values.Select(c => c.Item1).ToList(), Json);
        await Context.SaveSettingsAsync(new Dictionary<string, string?> { [IrDriver.CodesKey] = json }, ct);
        _codes = result;
        UpdateCapabilities(BuildCapabilities(result));
        Logger.LogInformation("{Name}: {Count} IR-Code(s) gespeichert", Name, result.Count);
        return Codes;
    }

    /// <summary>Power, PowerOn, PowerOff, Input:&lt;Name&gt; oder eine Befehlskennung ohne Leer- und Schrägzeichen.</summary>
    private static bool ValidId(string id)
    {
        if (id.StartsWith(IrCommandIds.InputPrefix, StringComparison.Ordinal))
        {
            var name = id[IrCommandIds.InputPrefix.Length..];
            return name.Length is > 0 and <= MaxLabelLength && name.Trim() == name;
        }
        return id.Length is > 0 and <= 60 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }

    // ---------- Zustand ----------

    private sealed record AssumedState(PowerState Power, string? Input);

    public override Task StartAsync(CancellationToken ct)
    {
        var assumed = new AssumedState(PowerState.Unknown, null);
        if (Context.Get(IrDriver.StateKey) is { } json)
        {
            try
            {
                assumed = JsonSerializer.Deserialize<AssumedState>(json, Json) ?? assumed;
            }
            catch (JsonException)
            {
            }
        }
        var hardware = _transceiver.Hardware;
        UpdateState(s => s with
        {
            Connection = hardware.CanSend ? ConnectionState.NotApplicable : ConnectionState.Disconnected,
            Power = assumed.Power,
            Input = assumed.Input,
        });
        if (!hardware.CanSend)
        {
            Logger.LogWarning("{Name}: kein IR-Sender ({Error})", Name, hardware.Error);
        }
        return Task.CompletedTask;
    }

    private async Task SetAssumedAsync(PowerState power, string? input, CancellationToken ct)
    {
        UpdateState(s => s with { Power = power, Input = input });
        var json = JsonSerializer.Serialize(new AssumedState(power, input), Json);
        await Context.SaveSettingsAsync(new Dictionary<string, string?> { [IrDriver.StateKey] = json }, ct);
    }

    public Task SetAssumedStateAsync(PowerState power, string? input, CancellationToken ct)
    {
        Logger.LogInformation("{Name}: vermuteter Zustand korrigiert auf {Power}{Input}", Name, power, input is null ? "" : $", {input}");
        return SetAssumedAsync(power, input, ct);
    }

    // ---------- Steuerung ----------

    /// <summary>
    /// Diskret: sendet immer (bringt einen falsch vermuteten Zustand wieder in Ordnung). Nur Umschalten: sendet nur,
    /// wenn der vermutete Zustand abweicht; „unbekannt“ gilt als aus. Nach dem Einschalten wird gewartet.
    /// </summary>
    public override async Task SetPowerAsync(bool on, CancellationToken ct)
    {
        var target = on ? PowerState.On : PowerState.Off;
        var current = State.Power == PowerState.Unknown ? PowerState.Off : State.Power;
        if (Capabilities.Power == PowerControl.Discrete)
        {
            await SendAsync(on ? IrCommandIds.PowerOn : IrCommandIds.PowerOff, ct);
        }
        else if (current != target)
        {
            await SendAsync(IrCommandIds.Power, ct);
        }
        else
        {
            Logger.LogDebug("{Name}: ist vermutlich schon {State}, nichts gesendet", Name, on ? "an" : "aus");
            await SetAssumedAsync(target, State.Input, ct);
            return;
        }
        await SetAssumedAsync(target, State.Input, ct);
        if (on && current != PowerState.On)
        {
            await Task.Delay(_powerOnDelay, ct);
        }
    }

    public override async Task SetInputAsync(string inputId, CancellationToken ct)
    {
        await SendAsync(IrCommandIds.InputPrefix + inputId, ct);
        await SetAssumedAsync(State.Power, inputId, ct);
        await Task.Delay(_inputDelay, ct);
    }

    public override async Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        await SendAsync(commandId, ct);
        if (commandId == IrCommandIds.Power)
        {
            // Umschalten über die Taste: vermuteten Zustand mitführen
            await SetAssumedAsync(State.Power == PowerState.On ? PowerState.Off : PowerState.On, State.Input, ct);
        }
    }

    private async Task SendAsync(string id, CancellationToken ct)
    {
        if (!_codes.TryGetValue(id, out var entry))
        {
            throw new NotSupportedException($"{Name}: für „{id}“ ist kein IR-Code angelernt");
        }
        var wait = _lastSend + _keyDelay - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, ct);
        }
        Logger.LogDebug("{Name} > IR {Id}: {Code}", Name, id, entry.Code);
        try
        {
            await _transceiver.SendAsync(entry.Code, entry.Entry.Repeats, ct);
        }
        catch (Exception ex) when (ex is LircException or InvalidOperationException)
        {
            throw new DeviceUnavailableException($"{Name}: {ex.Message}", ex);
        }
        finally
        {
            _lastSend = DateTime.UtcNow;
        }
    }
}
