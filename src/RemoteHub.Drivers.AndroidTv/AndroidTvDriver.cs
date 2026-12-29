using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>
/// Android TV und Google TV (z. B. Nvidia Shield) über das Android-TV-Remote-Protokoll v2.
/// Getestet mit der SHIELD TV P2897 (Android TV 11). Gekoppelt wird mit einem Code vom Bildschirm.
/// </summary>
public sealed class AndroidTvDriver : IDeviceDriver
{
    public const string TypeName = "androidtv";
    public const string HostKey = "host";
    public const string AppsKey = "apps";
    public const string CertificateKey = "certificate";
    public const string KeysKey = "keys";

    public const string DefaultApps =
        "com.netflix.ninja=Netflix, com.google.android.youtube.tv=YouTube, com.amazon.amazonvideo.livingroom=Prime Video, " +
        "com.disney.disneyplus=Disney+, com.plexapp.android=Plex, org.xbmc.kodi=Kodi";

    public string Type => TypeName;

    public string DisplayName => "Android TV (z. B. Nvidia Shield)";

    public string Description =>
        "Steuerung über das Netzwerk mit Rückmeldung (Android-TV-Remote-Protokoll). Beim Koppeln zeigt das Gerät einen Code am Fernseher.";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(HostKey, "Adresse", SettingKind.Host, Required: true, "IP-Adresse oder Hostname des Geräts"),
        new(AppsKey, "Apps", SettingKind.Text, Required: false,
            "Paketname mit Anzeigename, durch Komma getrennt: com.netflix.ninja=Netflix", DefaultApps),
        new(KeysKey, "Zusatztasten", SettingKind.Text, Required: false,
            "Android-Tastencodes mit Namen, z. B. für Kodi: KEYCODE_E=EPG, KEYCODE_C=Kontextmenü, KEYCODE_T=Untertitel"),
        new(CertificateKey, "Client-Zertifikat", SettingKind.Secret, Required: false,
            "Entsteht beim Koppeln. Das Zertifikat aus remotehub-probe lässt sich übernehmen: base64 -w0 atv-client.pfx"),
    ];

    public IDevice Create(DeviceContext context) => new AndroidTvDevice(context, AndroidTvOptions.Default);
}

public static class AndroidTvDriverExtensions
{
    public static IServiceCollection AddAndroidTvDriver(this IServiceCollection services) =>
        services.AddDeviceDriver<AndroidTvDriver>();
}
