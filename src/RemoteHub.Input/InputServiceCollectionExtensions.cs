using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Input;

public static class InputServiceCollectionExtensions
{
    /// <summary>Fernbedienungen über evdev. Ohne <c>/sys/class/input</c> (Windows, WSL) bleibt die Quelle leer.</summary>
    public static IServiceCollection AddEvdevInput(this IServiceCollection services)
    {
        services.AddSingleton<EvdevInputSource>();
        services.AddSingleton<IInputSource>(sp => sp.GetRequiredService<EvdevInputSource>());
        return services;
    }
}
