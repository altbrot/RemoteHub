using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.Fake;

/// <summary>
/// Testgerät ohne Hardware: merkt sich nur den Zustand und schreibt jeden Befehl ins Log. Nimmt auch Tastatureingaben an.
/// Damit lassen sich Oberfläche und Szenen ohne echte Geräte ausprobieren, auch unter Windows/WSL.
/// </summary>
public sealed class FakeDriver : IDeviceDriver
{
    public const string TypeName = "fake";
    public const string InputsKey = "inputs";
    public const string DelayKey = "delayMs";
    public const string DefaultInputs = "HDMI1, HDMI2, HDMI3, SAT";

    public string Type => TypeName;

    public string DisplayName => "Testgerät (ohne Hardware)";

    public string Description => "Merkt sich nur den Zustand und protokolliert jeden Befehl. Zum Ausprobieren ohne echte Geräte.";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(InputsKey, "Eingänge", SettingKind.Text, Required: false, "Durch Komma getrennt", DefaultInputs),
        new(DelayKey, "Verzögerung pro Befehl (ms)", SettingKind.Number, Required: false, "Simuliert ein langsames Gerät", "0"),
    ];

    public IDevice Create(DeviceContext context) => new FakeDevice(context);
}

internal sealed class FakeDevice : DeviceBase, IKeyboardDevice
{
    private static readonly VolumeRange VolumeRange = new(0, 98, 0.5m);
    private readonly TimeSpan _delay;

    public FakeDevice(DeviceContext context) : base(context, BuildCapabilities(context))
    {
        var delayMs = decimal.TryParse(context.Get(FakeDriver.DelayKey), NumberStyles.Number, CultureInfo.InvariantCulture, out var ms) ? ms : 0;
        _delay = TimeSpan.FromMilliseconds((double)Math.Clamp(delayMs, 0, 60_000));
    }

    private static DeviceCapabilities BuildCapabilities(DeviceContext context)
    {
        var inputs = (context.Get(FakeDriver.InputsKey) ?? FakeDriver.DefaultInputs)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(i => new DeviceInput(i, i))
            .ToList();

        return new DeviceCapabilities(
            PowerControl.Discrete,
            inputs,
            VolumeRange,
            [StandardCommands.Power, .. StandardCommands.Volume, .. StandardCommands.Navigation, StandardCommands.PlayPause, .. StandardCommands.Colors],
            ReportsState: true,
            Keyboard: true);
    }

    public override Task StartAsync(CancellationToken ct)
    {
        UpdateState(s => s with { Connection = ConnectionState.Connected, Power = PowerState.Off, Volume = 20, Muted = false });
        return Task.CompletedTask;
    }

    public override async Task SetPowerAsync(bool on, CancellationToken ct)
    {
        await SimulateAsync($"{(on ? "Ein" : "Aus")}", ct);
        UpdateState(s => s with { Power = on ? PowerState.On : PowerState.Off });
    }

    public override async Task SetInputAsync(string inputId, CancellationToken ct)
    {
        await SimulateAsync($"Eingang {inputId}", ct);
        UpdateState(s => s with { Input = inputId });
    }

    public override async Task SetVolumeAsync(decimal volume, CancellationToken ct)
    {
        await SimulateAsync($"Lautstärke {volume}", ct);
        UpdateState(s => s with { Volume = volume });
    }

    public override async Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        await SimulateAsync($"Befehl {commandId}", ct);
        UpdateState(s => commandId switch
        {
            "Power" => s with { Power = s.Power == PowerState.On ? PowerState.Off : PowerState.On },
            "VolumeUp" => s with { Volume = Math.Min(VolumeRange.Max, (s.Volume ?? 0) + VolumeRange.Step) },
            "VolumeDown" => s with { Volume = Math.Max(VolumeRange.Min, (s.Volume ?? 0) - VolumeRange.Step) },
            "Mute" => s with { Muted = !(s.Muted ?? false) },
            _ => s,
        });
    }

    public Task SendKeyAsync(ushort usage, KeyboardModifiers modifiers, CancellationToken ct) =>
        SimulateAsync(modifiers == KeyboardModifiers.None ? $"Taste 0x{usage:x2}" : $"Taste 0x{usage:x2} mit {modifiers}", ct);

    private async Task SimulateAsync(string action, CancellationToken ct)
    {
        if (_delay > TimeSpan.Zero)
        {
            await Task.Delay(_delay, ct);
        }
        Logger.LogInformation("Testgerät {Name}: {Action}", Name, action);
    }
}

public static class FakeDriverExtensions
{
    public static IServiceCollection AddFakeDriver(this IServiceCollection services) =>
        services.AddDeviceDriver<FakeDriver>();
}
