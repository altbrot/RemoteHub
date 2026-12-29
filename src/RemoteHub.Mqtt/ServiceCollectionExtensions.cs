using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Mqtt;

public static class ServiceCollectionExtensions
{
    /// <summary>Verbindung zum MQTT-Broker; meldet auch die Ereignisse der Fernbedienungen.</summary>
    public static IServiceCollection AddRemoteHubMqtt(this IServiceCollection services)
    {
        services.AddSingleton<MqttBridge>();
        services.AddHostedService(sp => sp.GetRequiredService<MqttBridge>());
        services.Replace(ServiceDescriptor.Singleton<IRemoteEventPublisher>(sp => sp.GetRequiredService<MqttBridge>()));
        return services;
    }
}
