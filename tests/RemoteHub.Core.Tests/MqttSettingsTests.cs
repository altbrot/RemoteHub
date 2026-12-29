using System.Text.Json;
using RemoteHub.Contracts;
using RemoteHub.Core.Config;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Mqtt;

namespace RemoteHub.Core.Tests;

/// <summary>MQTT-Einstellungen: prüfen, speichern (Passwort), Kennung des Hubs, Sichern und Laden.</summary>
public sealed class MqttSettingsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly MqttSettings Fhem = new(true, " fhem.local ", 1883, false, " hub ", "/remotehub/", false, "homeassistant");
    private CoreHost _host = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private MqttSettingsService Settings => _host.Get<MqttSettingsService>();

    public async ValueTask InitializeAsync() => _host = await CoreHost.StartAsync();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void Pruefen_vereinheitlicht_Eingaben()
    {
        var settings = MqttSettingsService.Validate(Fhem with { Username = "  " }, null);

        Assert.Equal(("fhem.local", null, "remotehub"), (settings.Host, settings.Username, settings.Prefix));
        // Ausgeschaltet darf die Adresse fehlen
        Assert.Equal("", MqttSettingsService.Validate(MqttSettings.Default, null).Host);
    }

    [Theory]
    [InlineData("", 1883, "remotehub", "homeassistant", "Settings.Host")]
    [InlineData("fhem local", 1883, "remotehub", "homeassistant", "Settings.Host")]
    [InlineData("fhem", 70000, "remotehub", "homeassistant", "Settings.Port")]
    [InlineData("fhem", 1883, "remote/#", "homeassistant", "Settings.Prefix")]
    [InlineData("fhem", 1883, "a//b", "homeassistant", "Settings.Prefix")]
    [InlineData("fhem", 1883, "remotehub", "", "Settings.DiscoveryPrefix")]
    [InlineData("fhem", 1883, "homeassistant", "homeassistant", "Settings.Prefix")]
    public void Ungueltige_Einstellungen(string host, int port, string prefix, string discovery, string field)
    {
        var ex = Assert.Throws<ValidationException>(() =>
            MqttSettingsService.Validate(Fhem with { Host = host, Port = port, Prefix = prefix, DiscoveryPrefix = discovery }, null));
        Assert.Contains(field, ex.Errors.Keys);
    }

    [Fact]
    public async Task Passwort_bleibt_bis_es_entfernt_wird()
    {
        var changed = 0;
        Settings.Changed += () => changed++;

        var saved = await Settings.SaveAsync(new MqttSettingsRequest(Fhem, "geheim"), Ct);
        Assert.True(saved.HasPassword);
        Assert.Equal("fhem.local", saved.Settings.Host);

        Assert.True((await Settings.SaveAsync(new MqttSettingsRequest(Fhem with { Port = 1884 }), Ct)).HasPassword);
        Assert.Equal("geheim", (await Settings.GetAsync(Ct)).Password);

        Assert.False((await Settings.SaveAsync(new MqttSettingsRequest(Fhem, ""), Ct)).HasPassword);
        Assert.Null((await Settings.GetAsync(Ct)).Password);
        Assert.Equal(3, changed);

        // Übersteht einen Neustart
        await Settings.SaveAsync(new MqttSettingsRequest(Fhem, "neu"), Ct);
        _host = await _host.RestartAsync();
        var stored = await Settings.GetAsync(Ct);
        Assert.Equal((1883, "neu", true), (stored.Settings.Port, stored.Password, stored.Settings.Enabled));
    }

    [Fact]
    public async Task Kennung_des_Hubs_bleibt()
    {
        var hubId = await Settings.GetHubIdAsync(Ct);

        Assert.Matches("^[0-9a-f]{8}$", hubId);
        Assert.Equal(hubId, await Settings.GetHubIdAsync(Ct));
        _host = await _host.RestartAsync();
        Assert.Equal(hubId, await Settings.GetHubIdAsync(Ct));
    }

    [Fact]
    public async Task Sichern_mit_Passwort_nur_auf_Wunsch()
    {
        await Settings.SaveAsync(new MqttSettingsRequest(Fhem, "geheim"), Ct);
        var backup = _host.Get<ConfigBackupService>();

        var without = await backup.ExportAsync(includeSecrets: false, Ct);
        var with = await backup.ExportAsync(includeSecrets: true, Ct);

        Assert.Equal("fhem.local", without.Mqtt!.Settings.Host);
        Assert.Null(without.Mqtt.Password);
        Assert.Equal("geheim", with.Mqtt!.Password);
        Assert.Equal(await Settings.GetHubIdAsync(Ct), with.Mqtt.HubId);
    }

    [Fact]
    public async Task Laden_uebernimmt_MQTT_und_behaelt_fehlendes_Passwort()
    {
        await Settings.SaveAsync(new MqttSettingsRequest(Fhem, "geheim"), Ct);
        var backup = _host.Get<ConfigBackupService>();
        var file = ConfigBackupService.Parse(JsonSerializer.Serialize(await backup.ExportAsync(includeSecrets: false, Ct), Web));
        var restored = file with
        {
            Mqtt = file.Mqtt! with { Settings = file.Mqtt.Settings with { Host = "mosquitto", HomeAssistant = true }, HubId = "12345678" },
        };
        var changed = 0;
        Settings.Changed += () => changed++;

        await backup.RestoreAsync(restored, Ct);

        var stored = await Settings.GetAsync(Ct);
        Assert.Equal(("mosquitto", true, "geheim"), (stored.Settings.Host, stored.Settings.HomeAssistant, stored.Password));
        Assert.Equal("12345678", await Settings.GetHubIdAsync(Ct));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Aeltere_Sicherung_ohne_MQTT_aendert_nichts()
    {
        await Settings.SaveAsync(new MqttSettingsRequest(Fhem, "geheim"), Ct);
        var backup = _host.Get<ConfigBackupService>();
        var file = await backup.ExportAsync(includeSecrets: true, Ct);

        await backup.RestoreAsync(file with { Mqtt = null }, Ct);

        var stored = await Settings.GetAsync(Ct);
        Assert.Equal(("fhem.local", "geheim"), (stored.Settings.Host, stored.Password));
    }

    [Fact]
    public async Task Ungueltiges_MQTT_in_der_Sicherung_wird_abgelehnt()
    {
        var backup = _host.Get<ConfigBackupService>();
        var file = await backup.ExportAsync(includeSecrets: false, Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            backup.RestoreAsync(file with { Mqtt = file.Mqtt! with { Settings = Fhem with { Prefix = "a+b" } } }, Ct));

        Assert.StartsWith("MQTT:", Assert.Single(ex.Errors["Datei"]));
    }
}
