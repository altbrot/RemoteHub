namespace RemoteHub.Core.Remotes;

/// <summary>Taste mit der Wirkung „Ereignis“ (<see cref="Contracts.RemoteActionKind.Event"/>).</summary>
public sealed record RemoteEvent(int RemoteId, string RemoteName, string Name);

/// <summary>
/// Meldet Ereignisse von Tasten nach außen. MQTT setzt das um (<c>RemoteHub.Mqtt</c>); ohne MQTT scheitert jedes
/// Ereignis mit einer Meldung, die die Oberfläche bei der gedrückten Taste zeigt.
/// </summary>
public interface IRemoteEventPublisher
{
    /// <exception cref="InvalidOperationException">Das Ereignis kann gerade nicht gemeldet werden, z. B. ohne Verbindung.</exception>
    void Publish(RemoteEvent remoteEvent);
}

internal sealed class NoRemoteEventPublisher : IRemoteEventPublisher
{
    public void Publish(RemoteEvent remoteEvent) =>
        throw new InvalidOperationException("Ereignisse gehen über MQTT, das ist nicht eingerichtet");
}
