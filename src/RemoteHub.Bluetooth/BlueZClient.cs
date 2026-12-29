using Tmds.DBus.Protocol;

namespace RemoteHub.Bluetooth;

/// <summary>Ein Objekt von BlueZ mit seinen Schnittstellen und Eigenschaften (aus GetManagedObjects).</summary>
public sealed record BlueZObject(string Path, IReadOnlyDictionary<string, Dictionary<string, VariantValue>> Interfaces)
{
    public bool Has(string iface) => Interfaces.ContainsKey(iface);

    public VariantValue? Get(string iface, string property)
    {
        if (Interfaces.TryGetValue(iface, out var properties) && properties.TryGetValue(property, out var value))
        {
            return value;
        }
        return null;
    }

    public string? GetString(string iface, string property) => Get(iface, property) switch
    {
        { Type: VariantValueType.String } value => value.GetString(),
        { Type: VariantValueType.ObjectPath } value => value.GetObjectPathAsString(),
        _ => null,
    };

    public bool GetBool(string iface, string property) =>
        Get(iface, property) is { Type: VariantValueType.Bool } value && value.GetBool();
}

/// <summary>
/// Aufrufe an BlueZ über den System-D-Bus. Die Nachrichten entstehen in synchronen Methoden,
/// weil <see cref="MessageWriter"/> ein ref struct ist und kein await überdauern darf.
/// </summary>
internal static class BlueZClient
{
    public const string Service = "org.bluez";
    public const string AdapterInterface = "org.bluez.Adapter1";
    public const string DeviceInterface = "org.bluez.Device1";

    public static Task<List<BlueZObject>> GetManagedObjectsAsync(DBusConnection bus) => GetManagedObjectsAsync(bus, Service, "/");

    public static Task<List<BlueZObject>> GetManagedObjectsAsync(DBusConnection bus, string destination, string path) =>
        bus.CallMethodAsync(CreateGetManagedObjects(bus, destination, path), static (message, _) => ReadManagedObjects(message), null);

    public static Task SetPropertyAsync(DBusConnection bus, string path, string iface, string name, VariantValue value) =>
        bus.CallMethodAsync(CreateSetProperty(bus, path, iface, name, value));

    /// <summary>Methoden der Form <c>X(o)</c>, <c>X(o, s)</c> oder <c>X(o, a{sv})</c> mit leeren Optionen.</summary>
    public static Task CallAsync(DBusConnection bus, string path, string iface, string member, string objectPath, string? text = null, bool withOptions = false) =>
        bus.CallMethodAsync(CreateCall(bus, path, iface, member, objectPath, text, withOptions ? new Dictionary<string, VariantValue>() : null));

    /// <summary>Methoden der Form <c>X(o, a{sv})</c> oder <c>X(o, s, a{sv})</c> mit Optionen, z. B. ProfileManager1.RegisterProfile.</summary>
    public static Task CallAsync(DBusConnection bus, string path, string iface, string member, string objectPath, string? text, IReadOnlyDictionary<string, VariantValue> options) =>
        bus.CallMethodAsync(CreateCall(bus, path, iface, member, objectPath, text, options));

    /// <summary>Methode ohne Argumente, z. B. Device1.Disconnect.</summary>
    public static Task CallWithoutArgumentsAsync(DBusConnection bus, string path, string iface, string member) =>
        bus.CallMethodAsync(CreateCallWithoutArguments(bus, path, iface, member));

    /// <summary>Eindeutiger Busname des laufenden bluetoothd; ändert sich bei jedem Neustart des Diensts.</summary>
    public static Task<string> GetServiceOwnerAsync(DBusConnection bus) =>
        bus.CallMethodAsync(CreateGetNameOwner(bus), static (message, _) => message.GetBodyReader().ReadString(), null);

    private static MessageBuffer CreateCallWithoutArguments(DBusConnection bus, string path, string iface, string member)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, iface, member, null, MessageFlags.None);
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateGetNameOwner(DBusConnection bus)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", "s", MessageFlags.None);
        writer.WriteString(Service);
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateGetManagedObjects(DBusConnection bus, string destination, string path)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(destination, path, "org.freedesktop.DBus.ObjectManager", "GetManagedObjects", null, MessageFlags.None);
        return writer.CreateMessage();
    }

    private static List<BlueZObject> ReadManagedObjects(Message message)
    {
        var reader = message.GetBodyReader();
        var result = new List<BlueZObject>();
        var objects = reader.ReadDictionaryStart();
        while (reader.HasNext(objects))
        {
            var path = reader.ReadObjectPathAsString();
            var interfaces = new Dictionary<string, Dictionary<string, VariantValue>>();
            var ifaces = reader.ReadDictionaryStart();
            while (reader.HasNext(ifaces))
            {
                var name = reader.ReadString();
                interfaces[name] = reader.ReadDictionaryOfStringToVariantValue();
            }
            result.Add(new BlueZObject(path, interfaces));
        }
        return result;
    }

    private static MessageBuffer CreateSetProperty(DBusConnection bus, string path, string iface, string name, VariantValue value)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, "org.freedesktop.DBus.Properties", "Set", "ssv", MessageFlags.None);
        writer.WriteString(iface);
        writer.WriteString(name);
        writer.WriteVariant(value);
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateCall(DBusConnection bus, string path, string iface, string member, string objectPath, string? text, IReadOnlyDictionary<string, VariantValue>? options)
    {
        using var writer = bus.GetMessageWriter();
        var signature = "o" + (text is null ? "" : "s") + (options is null ? "" : "a{sv}");
        writer.WriteMethodCallHeader(Service, path, iface, member, signature, MessageFlags.None);
        writer.WriteObjectPath(objectPath);
        if (text is not null)
        {
            writer.WriteString(text);
        }
        if (options is not null)
        {
            var dictionary = writer.WriteDictionaryStart();
            foreach (var (name, value) in options)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString(name);
                writer.WriteVariant(value);
            }
            writer.WriteDictionaryEnd(dictionary);
        }
        return writer.CreateMessage();
    }
}
