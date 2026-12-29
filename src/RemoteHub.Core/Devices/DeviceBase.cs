using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;

namespace RemoteHub.Core.Devices;

/// <summary>Grundlage für Treiber: verwaltet Zustand und Fähigkeiten und meldet Änderungen.</summary>
public abstract class DeviceBase : IDevice
{
    private readonly Lock _gate = new();
    private DeviceState _state = DeviceState.Initial;
    private DeviceCapabilities _capabilities;

    protected DeviceBase(DeviceContext context, DeviceCapabilities capabilities)
    {
        Context = context;
        _capabilities = capabilities;
    }

    protected DeviceContext Context { get; }

    protected ILogger Logger => Context.Logger;

    public string Name => Context.Name;

    public DeviceState State
    {
        get { lock (_gate) return _state; }
    }

    public DeviceCapabilities Capabilities
    {
        get { lock (_gate) return _capabilities; }
    }

    public event EventHandler? Changed;

    protected void UpdateState(Func<DeviceState, DeviceState> update)
    {
        lock (_gate)
        {
            var next = update(_state);
            if (next == _state)
            {
                return;
            }
            _state = next;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected void UpdateCapabilities(DeviceCapabilities capabilities)
    {
        lock (_gate)
        {
            _capabilities = capabilities;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public virtual Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public virtual Task SetPowerAsync(bool on, CancellationToken ct) => throw NotSupported("Ein/Aus");

    public virtual Task SetInputAsync(string inputId, CancellationToken ct) => throw NotSupported("Eingangswahl");

    public virtual Task SetVolumeAsync(decimal volume, CancellationToken ct) => throw NotSupported("Lautstärke");

    public virtual Task SendCommandAsync(string commandId, CancellationToken ct) => throw NotSupported("Befehle");

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private NotSupportedException NotSupported(string what) => new($"{Name}: {what} wird nicht unterstützt");
}
