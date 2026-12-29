using RemoteHub.Contracts;

namespace RemoteHub.Core.Devices;

public sealed class DriverRegistry
{
    private readonly Dictionary<string, IDeviceDriver> _drivers;

    public DriverRegistry(IEnumerable<IDeviceDriver> drivers)
    {
        _drivers = new Dictionary<string, IDeviceDriver>(StringComparer.Ordinal);
        foreach (var driver in drivers)
        {
            if (!_drivers.TryAdd(driver.Type, driver))
            {
                throw new InvalidOperationException($"Treiberkennung {driver.Type} ist doppelt registriert");
            }
        }
    }

    public IReadOnlyCollection<IDeviceDriver> All => _drivers.Values;

    public IDeviceDriver? Find(string type) => _drivers.GetValueOrDefault(type);

    public static DriverInfo Describe(IDeviceDriver driver) =>
        new(driver.Type, driver.DisplayName, driver.Description, driver.Settings);
}
