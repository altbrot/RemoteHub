namespace RemoteHub.Core.Devices;

public sealed class DeviceNotFoundException(int id) : Exception($"Gerät {id} gibt es nicht")
{
    public int DeviceId { get; } = id;
}

/// <summary>Ungültige Eingaben. Schlüssel ist das betroffene Feld, z. B. <c>Name</c> oder <c>Settings.host</c>.</summary>
public sealed class ValidationException(IDictionary<string, string[]> errors)
    : Exception(string.Join("; ", errors.SelectMany(e => e.Value)))
{
    public IDictionary<string, string[]> Errors { get; } = errors;

    public ValidationException(string field, string message) : this(new Dictionary<string, string[]> { [field] = [message] })
    {
    }
}

/// <summary>Das Gerät kann den Befehl gerade nicht ausführen, z. B. weil es nicht erreichbar ist.</summary>
public sealed class DeviceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
