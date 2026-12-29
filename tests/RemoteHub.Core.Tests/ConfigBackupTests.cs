using System.Text.Json;
using RemoteHub.Contracts;
using RemoteHub.Core.Config;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

public sealed class ConfigBackupTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private CoreHost _host = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConfigBackupService Service => _host.Get<ConfigBackupService>();

    public async ValueTask InitializeAsync() => _host = await CoreHost.StartAsync();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    /// <summary>Testgerät mit geheimem Schlüssel aus dem Koppeln, Fake-Gerät, Szene und Fernbedienung mit Belegung.</summary>
    private async Task<(DeviceInfo Tv, DeviceInfo Avr, SceneInfo Scene)> SetUpAsync()
    {
        var tv = await _host.Devices.CreateAsync(new DeviceRequest("Fernseher", TestDriver.TypeName,
            new Dictionary<string, string> { ["host"] = "tv.local" }), Ct);
        await _host.Manager.Get(tv.Id).StartPairingAsync(Ct);
        var avr = await _host.Devices.CreateAsync(new DeviceRequest("Denon", FakeDriver.TypeName,
            new Dictionary<string, string> { ["inputs"] = "SAT, GAME" }), Ct);
        var scene = await _host.SceneService.CreateAsync(new SceneRequest("Fernsehen", [new SceneDevice(avr.Id, "SAT", 25)],
            [new SceneStep(SceneStepKind.Delay, DelayMs: 100)]), Ct);
        var remote = await _host.Remotes.AdoptAsync(new RemoteAdoptRequest(SimulatedInputSource.Identity), Ct);
        await _host.Remotes.SetButtonsAsync(remote.Id!.Value,
            [new RemoteButtonMapping("KEY_RED", new RemoteAction(RemoteActionKind.Scene, SceneId: scene.Id))], Ct);
        return (tv, avr, scene);
    }

    /// <summary>Wie über die API: als JSON-Datei und zurück.</summary>
    private static ConfigBackup ThroughFile(ConfigBackup backup) => ConfigBackupService.Parse(JsonSerializer.Serialize(backup, Web));

    private string StoredSecret(int id) => _host.Manager.Get(id).Config.Settings.GetValueOrDefault("token") ?? "";

    [Fact]
    public async Task Schluessel_nur_auf_Wunsch()
    {
        var (tv, avr, _) = await SetUpAsync();

        var without = await Service.ExportAsync(includeSecrets: false, Ct);
        var with = await Service.ExportAsync(includeSecrets: true, Ct);

        Assert.False(without.IncludesSecrets);
        Assert.DoesNotContain("token", without.Devices.Single(d => d.Id == tv.Id).Settings.Keys);
        Assert.Equal("tv.local", without.Devices.Single(d => d.Id == tv.Id).Settings["host"]);
        Assert.True(with.IncludesSecrets);
        Assert.Equal("aus-dem-pairing", with.Devices.Single(d => d.Id == tv.Id).Settings["token"]);
        Assert.Equal("SAT, GAME", with.Devices.Single(d => d.Id == avr.Id).Settings["inputs"]);
        Assert.Equal(ConfigBackup.FormatName, with.Format);
        Assert.Equal(ConfigBackup.CurrentSchemaVersion, with.SchemaVersion);
    }

    [Fact]
    public async Task Laden_stellt_den_gesicherten_Stand_wieder_her()
    {
        var (tv, avr, scene) = await SetUpAsync();
        var backup = ThroughFile(await Service.ExportAsync(includeSecrets: true, Ct));

        // Danach geändert: Gerät gelöscht, eines neu, Szene umbenannt, Fernbedienung entfernt
        await _host.Devices.DeleteAsync(avr.Id, Ct);
        var extra = await _host.Devices.CreateAsync(new DeviceRequest("Beamer", FakeDriver.TypeName), Ct);
        await _host.SceneService.UpdateAsync(scene.Id, new SceneRequest("Kino", []), Ct);
        var remotes = await _host.Remotes.ListAsync(Ct);
        await _host.Remotes.DeleteAsync(remotes.Single(r => r.Id is not null).Id!.Value, Ct);

        var result = await Service.RestoreAsync(backup, Ct);

        Assert.Equal((2, 1, 1), (result.Devices, result.Scenes, result.Remotes));
        Assert.True(File.Exists(Path.Combine(_host.DataPath, "backups", result.BackupFile)));
        var devices = _host.Devices.List();
        Assert.Equal(["Fernseher", "Denon"], devices.Select(d => d.Name));
        Assert.Equal([tv.Id, avr.Id], devices.Select(d => d.Id));
        Assert.DoesNotContain(devices, d => d.Id == extra.Id);
        Assert.Equal("aus-dem-pairing", StoredSecret(tv.Id));
        Assert.Equal(["SAT", "GAME"], devices[1].Capabilities.Inputs.Select(i => i.Id));

        var restoredScene = Assert.Single(await _host.SceneService.ListAsync(Ct));
        Assert.Equal((scene.Id, "Fernsehen"), (restoredScene.Id, restoredScene.Name));
        Assert.Equal([new SceneDevice(avr.Id, "SAT", 25)], restoredScene.Devices);

        var remote = Assert.Single(await _host.Remotes.ListAsync(Ct), r => r.Id is not null);
        Assert.Equal(SimulatedInputSource.Identity, remote.Identity);
        Assert.Equal(new RemoteAction(RemoteActionKind.Scene, SceneId: scene.Id), Assert.Single(remote.Buttons).Press);
    }

    [Fact]
    public async Task Ohne_Schluessel_bleiben_die_vorhandenen_Kopplungen()
    {
        var (tv, _, _) = await SetUpAsync();
        var backup = ThroughFile(await Service.ExportAsync(includeSecrets: false, Ct));

        var result = await Service.RestoreAsync(backup, Ct);

        Assert.Equal(["Fernseher"], result.KeptSecrets);
        Assert.Equal("aus-dem-pairing", StoredSecret(tv.Id));
    }

    [Fact]
    public async Task Laden_beendet_die_aktive_Szene()
    {
        var (_, _, scene) = await SetUpAsync();
        var backup = await Service.ExportAsync(includeSecrets: true, Ct);
        await _host.Scenes.StartSceneAsync(scene.Id, Ct);

        await Service.RestoreAsync(backup, Ct);

        Assert.Null(_host.Scenes.Status.ActiveSceneId);
        Assert.False(_host.Scenes.Status.Running);
        _host = await _host.RestartAsync();
        Assert.Null(_host.Scenes.Status.ActiveSceneId);
    }

    [Fact]
    public async Task Geladener_Stand_uebersteht_einen_Neustart()
    {
        await SetUpAsync();
        var backup = await Service.ExportAsync(includeSecrets: true, Ct);
        await Service.RestoreAsync(backup with { Devices = [backup.Devices[1] with { Name = "AVR" }], Scenes = [], Remotes = [] }, Ct);

        _host = await _host.RestartAsync();

        Assert.Equal(["AVR"], _host.Devices.List().Select(d => d.Name));
        Assert.Empty(await _host.SceneService.ListAsync(Ct));
        // Neue Geräte bekommen danach eine freie Kennung
        var added = await _host.Devices.CreateAsync(new DeviceRequest("Neu", FakeDriver.TypeName), Ct);
        Assert.True(added.Id > backup.Devices.Max(d => d.Id));
    }

    [Theory]
    [InlineData("kein json", "kein gültiges JSON")]
    [InlineData("[]", "Keine Sicherung")]
    [InlineData("""{"format":"etwas-anderes","schemaVersion":1}""", "Keine Sicherung")]
    [InlineData("""{"format":"remotehub-einstellungen"}""", "Fassung")]
    [InlineData("""{"format":"remotehub-einstellungen","schemaVersion":99}""", "neueren Version")]
    public void Falsche_Dateien_werden_abgelehnt(string json, string message)
    {
        var ex = Assert.Throws<ValidationException>(() => ConfigBackupService.Parse(json));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task Doppelte_Namen_werden_abgelehnt_und_nichts_geaendert()
    {
        await SetUpAsync();
        var backup = await Service.ExportAsync(includeSecrets: true, Ct);
        var broken = backup with { Devices = [backup.Devices[0], backup.Devices[1] with { Name = "FERNSEHER" }] };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Service.RestoreAsync(broken, Ct));

        Assert.Contains("doppelt", ex.Message);
        Assert.Equal(["Fernseher", "Denon"], _host.Devices.List().Select(d => d.Name));
        Assert.False(Directory.Exists(Path.Combine(_host.DataPath, "backups")));
    }
}
