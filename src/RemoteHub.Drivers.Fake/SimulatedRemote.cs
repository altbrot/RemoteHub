using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Drivers.Fake;

/// <summary>
/// Simulierte Fernbedienung für Entwicklung und Tests, ohne Hardware: zwei Eingabegeräte wie ein 2,4-GHz-Dongle.
/// Nur aktiv mit <c>RemoteHub:Remotes:Simulated = true</c>. Tasten über <see cref="Send"/> bzw. <see cref="PressAsync"/>.
/// </summary>
public sealed class SimulatedInputSource(IOptions<RemoteOptions> options) : IInputSource
{
    /// <summary>pid.codes-Testkennung 1209:0001.</summary>
    public const string Identity = "usb:1209:0001";

    private static readonly IReadOnlyList<InputDeviceInfo> SimulatedDevices =
    [
        new("/dev/input/simulated0", "Testfernbedienung", RemoteGrouping.BusUsb, 0x1209, 0x0001, "simulated/input0", "", HasKeys: true),
        new("/dev/input/simulated1", "Testfernbedienung Consumer Control", RemoteGrouping.BusUsb, 0x1209, 0x0001, "simulated/input1", "", HasKeys: true),
    ];

    private volatile bool _connected = true;
    private volatile IReadOnlySet<string> _active = new HashSet<string>();

    public bool Enabled => options.Value.Simulated;

    /// <summary>Angesteckt; Abziehen und Anstecken lässt sich damit nachspielen.</summary>
    public bool Connected
    {
        get => _connected;
        set
        {
            _connected = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Vom Hub verwendet (exklusiv belegt).</summary>
    public bool Active => Enabled && Connected && _active.Contains(Identity);

    public IReadOnlyList<InputDeviceInfo> Devices => Enabled && Connected ? SimulatedDevices : [];

    public IReadOnlyDictionary<string, string> Errors { get; } = new Dictionary<string, string>();

    public event Action? Changed;

    public event Action<InputButtonEvent>? Button;

    public void SetActive(IReadOnlySet<string> identities) => _active = identities;

    public void Start()
    {
    }

    public void Stop() => _active = new HashSet<string>();

    /// <summary>Ein Ereignis wie vom Kernel: 1 gedrückt, 0 losgelassen, 2 Wiederholung. Ohne Wirkung, wenn nicht aktiv.</summary>
    public bool Send(string button, int value)
    {
        var code = InputKeyNames.Code(button) ?? throw new ArgumentException($"Unbekannte Taste {button}", nameof(button));
        if (!Active)
        {
            return false;
        }
        Button?.Invoke(new InputButtonEvent(Identity, SimulatedDevices[0].Node, code, null, value));
        return true;
    }

    /// <summary>Drücken, halten, loslassen.</summary>
    public async Task<bool> PressAsync(string button, TimeSpan hold = default)
    {
        if (!Send(button, InputButtonEvent.Pressed))
        {
            return false;
        }
        if (hold > TimeSpan.Zero)
        {
            await Task.Delay(hold);
        }
        Send(button, InputButtonEvent.Released);
        return true;
    }
}

public static class SimulatedRemoteServiceCollectionExtensions
{
    /// <summary>Registriert die simulierte Fernbedienung; aktiv wird sie erst über die Einstellung <c>Simulated</c>.</summary>
    public static IServiceCollection AddSimulatedRemote(this IServiceCollection services)
    {
        services.AddSingleton<SimulatedInputSource>();
        services.AddSingleton<IInputSource>(sp => sp.GetRequiredService<SimulatedInputSource>());
        return services;
    }
}
