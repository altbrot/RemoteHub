using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Core.Panel;

namespace RemoteHub.Gpio;

public static class GpioServiceCollectionExtensions
{
    /// <summary>Status-LED und Taster über GPIO. Ohne <c>/dev/gpiochip*</c> (Windows, WSL) bleiben sie aus.</summary>
    public static IServiceCollection AddGpioPanel(this IServiceCollection services)
    {
        services.AddSingleton<IPanelHardware, GpioPanel>();
        return services;
    }
}
