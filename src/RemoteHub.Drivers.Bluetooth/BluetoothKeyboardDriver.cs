using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.Bluetooth;

/// <summary>
/// Der Hub als Bluetooth-Tastatur (klassisches Bluetooth, HID-Profil), wie das Harmony-Gerät „Windows Computer“.
/// Für Tasten, die das Android-TV-Remote-Protokoll nicht durchlässt, z. B. die Tastatur-Kürzel von Kodi.
/// Koppeln startet in der Oberfläche; der Hub kann nur eine Tastatur anbieten.
/// </summary>
public sealed class BluetoothKeyboardDriver : IDeviceDriver
{
    public const string TypeName = "btkeyboard";
    public const string NameKey = "name";
    public const string KeysKey = "keys";
    public const string AdapterKey = "adapter";
    public const string DefaultName = "RemoteHub Tastatur";
    public const string DefaultKeys = "e=EPG, c=Kontextmenü, i=Info, t=Untertitel, m=Player-Menü, o=Codec-Info";

    public string Type => TypeName;

    public string DisplayName => "Bluetooth-Tastatur (z. B. für Kodi)";

    public string Description =>
        "Der Hub meldet sich per Bluetooth als Tastatur. Nach dem Anlegen „Koppeln“ wählen und an der Shield unter " +
        "Einstellungen → Fernbedienungen & Zubehör → Zubehör hinzufügen den Hub auswählen. Danach verbindet sich der Hub " +
        "von selbst, auch nach Neustarts. Braucht BlueZ ohne Plugin „input“ (stellt install.sh ein).";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(NameKey, "Name beim Koppeln", SettingKind.Text, Required: false, null, DefaultName),
        new(KeysKey, "Tasten", SettingKind.Text, Required: false,
            "Taste=Name, durch Komma getrennt. Tasten: Buchstaben, Ziffern, F1–F12, ENTER, ESC, SPACE, CTRL+…, SHIFT+…", DefaultKeys),
        new(AdapterKey, "Bluetooth-Adapter", SettingKind.Text, Required: false, "z. B. hci0, sonst der erste"),
    ];

    public IDevice Create(DeviceContext context) => new BluetoothKeyboardDevice(context, BluetoothKeyboardOptions.Default);
}

public static class BluetoothKeyboardDriverExtensions
{
    public static IServiceCollection AddBluetoothKeyboardDriver(this IServiceCollection services) =>
        services.AddDeviceDriver<BluetoothKeyboardDriver>();
}
