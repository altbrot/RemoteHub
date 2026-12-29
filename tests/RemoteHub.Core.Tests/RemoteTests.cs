using System.Diagnostics;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Tests;

/// <summary>Tastenbelegung der Szenen und Fernbedienung der aktiven Szene.</summary>
public sealed class RemoteTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private int _avr;
    private int _shield;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _avr = (await _host.Devices.CreateAsync(new DeviceRequest("AVR", RecordingDriver.TypeName), Ct)).Id;
        _shield = (await _host.Devices.CreateAsync(new DeviceRequest("Shield", RecordingDriver.TypeName), Ct)).Id;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private SceneKeys Keys(
        Dictionary<string, int>? groups = null, SceneKeyBinding[]? overrides = null, SceneExtraKey[]? extras = null) =>
        new(groups ?? new() { ["Volume"] = _avr, ["Navigation"] = _shield, ["Playback"] = _avr }, overrides, extras);

    /// <summary>Legt die Szene an, startet sie und wartet das Ende ab; danach ist das Protokoll leer.</summary>
    private async Task<SceneInfo> ActiveSceneAsync(SceneKeys keys)
    {
        var scene = await _host.SceneService.CreateAsync(
            new SceneRequest("Fernsehen", [new SceneDevice(_avr), new SceneDevice(_shield)], Keys: keys), Ct);
        await _host.Scenes.StartSceneAsync(scene.Id, Ct);
        var watch = Stopwatch.StartNew();
        while (_host.Scenes.Status.Running)
        {
            Assert.True(watch.ElapsedMilliseconds < 10_000, "Ablauf wird nicht fertig");
            await Task.Delay(20, Ct);
        }
        _host.Calls.Clear();
        return scene;
    }

    [Fact]
    public async Task Tastengruppen_gehen_an_ihr_Geraet()
    {
        await ActiveSceneAsync(Keys());

        await _host.Remote.PressAsync("VolumeUp", Ct);
        await _host.Remote.PressAsync("up", Ct);
        var target = await _host.Remote.PressAsync("PlayPause", Ct);

        Assert.Equal(["AVR: Befehl VolumeUp", "Shield: Befehl Up", "AVR: Befehl PlayPause"], _host.Calls.Entries);
        Assert.Equal(new RemoteKey("PlayPause", "Wiedergabe/Pause", _avr, "AVR", "PlayPause"), target);
    }

    [Fact]
    public async Task Einzelne_Taste_abweichend_belegt()
    {
        await ActiveSceneAsync(Keys(overrides: [new SceneKeyBinding("Ok", _avr, "home")]));

        await _host.Remote.PressAsync("Ok", Ct);
        await _host.Remote.PressAsync("Up", Ct);

        Assert.Equal(["AVR: Befehl Home", "Shield: Befehl Up"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Taste_die_das_Geraet_nicht_kennt_bleibt_frei()
    {
        await ActiveSceneAsync(Keys());

        var layout = await _host.Remote.GetLayoutAsync(Ct);

        Assert.Contains(layout.Keys, k => k.Key == "PlayPause" && k.DeviceId == _avr);
        Assert.DoesNotContain(layout.Keys, k => k.Key == "Stop");
        Assert.DoesNotContain(layout.Keys, k => k.Key == "Red");
        var error = await Assert.ThrowsAsync<RemoteKeyNotAssignedException>(() => _host.Remote.PressAsync("Stop", Ct));
        Assert.Contains("„Stopp“", error.Message);
        Assert.Empty(_host.Calls.Entries);
    }

    [Fact]
    public async Task Zusatztasten()
    {
        await ActiveSceneAsync(Keys(extras: [new SceneExtraKey(" EPG ", _shield, "Menu"), new SceneExtraKey("Home AVR", _avr, "Home")]));

        var layout = await _host.Remote.GetLayoutAsync(Ct);
        await _host.Remote.PressExtraAsync(0, Ct);

        Assert.Equal([new RemoteExtraKey(0, "EPG", _shield, "Shield"), new RemoteExtraKey(1, "Home AVR", _avr, "AVR")], layout.Extras);
        Assert.Equal(["Shield: Befehl Menu"], _host.Calls.Entries);
        await Assert.ThrowsAsync<RemoteKeyNotAssignedException>(() => _host.Remote.PressExtraAsync(2, Ct));
    }

    [Fact]
    public async Task Ohne_aktive_Szene_ist_nichts_belegt()
    {
        Assert.Equal(RemoteLayout.Empty, await _host.Remote.GetLayoutAsync(Ct));
        var error = await Assert.ThrowsAsync<RemoteKeyNotAssignedException>(() => _host.Remote.PressAsync("VolumeUp", Ct));
        Assert.Equal("Keine Szene aktiv", error.Message);
    }

    [Fact]
    public async Task Geaenderte_Belegung_gilt_sofort()
    {
        var scene = await ActiveSceneAsync(Keys());
        await _host.SceneService.UpdateAsync(scene.Id, new SceneRequest(scene.Name, scene.Devices,
            Keys: Keys(new() { ["Volume"] = _shield })), Ct);

        await _host.Remote.PressAsync("VolumeDown", Ct);

        Assert.Equal(["Shield: Befehl VolumeDown"], _host.Calls.Entries);
        Assert.DoesNotContain((await _host.Remote.GetLayoutAsync(Ct)).Keys, k => k.Key == "Up");
    }

    [Fact]
    public async Task Belegung_bleibt_nach_Neustart_erhalten()
    {
        await ActiveSceneAsync(Keys(overrides: [new SceneKeyBinding("Info", _avr, "Menu")], extras: [new SceneExtraKey("EPG", _shield, "Menu")]));

        _host = await _host.RestartAsync();
        var layout = await _host.Remote.GetLayoutAsync(Ct);

        Assert.Equal("Fernsehen", layout.SceneName);
        Assert.Contains(new RemoteKey("Info", "Info", _avr, "AVR", "Menu"), layout.Keys);
        Assert.Contains(layout.Keys, k => k.Key == "VolumeUp" && k.DeviceId == _avr);
        Assert.Single(layout.Extras);
    }

    [Fact]
    public async Task Belegung_wird_geprueft()
    {
        async Task<ValidationException> Invalid(SceneKeys keys) => await Assert.ThrowsAsync<ValidationException>(() =>
            _host.SceneService.CreateAsync(new SceneRequest("Kino", [], Keys: keys), Ct));

        Assert.Contains("Keys.Groups.Licht", (await Invalid(new(new Dictionary<string, int> { ["Licht"] = _avr }))).Errors.Keys);
        Assert.Contains("Keys.Groups.Volume", (await Invalid(new(new Dictionary<string, int> { ["Volume"] = 999 }))).Errors.Keys);
        Assert.Contains("Keys.Overrides[0]", (await Invalid(new(Overrides: [new SceneKeyBinding("Teleport", _avr, "Ok")]))).Errors.Keys);
        Assert.Contains("Keys.Overrides[0]", (await Invalid(new(Overrides: [new SceneKeyBinding("Ok", _avr, "Fliegen")]))).Errors.Keys);
        Assert.Contains("Keys.Overrides[1]", (await Invalid(new(Overrides: [new SceneKeyBinding("Ok", _avr, "Ok"), new SceneKeyBinding("ok", _shield, "Ok")]))).Errors.Keys);
        Assert.Contains("Keys.Extras[0]", (await Invalid(new(Extras: [new SceneExtraKey("  ", _avr, "Ok")]))).Errors.Keys);
        Assert.Contains("Keys.Extras[0]", (await Invalid(new(Extras: [new SceneExtraKey("EPG", 999, "Ok")]))).Errors.Keys);
    }

    [Fact]
    public async Task Gruppen_und_Befehle_werden_in_ihrer_Schreibweise_gespeichert()
    {
        var scene = await _host.SceneService.CreateAsync(new SceneRequest("Kino", [],
            Keys: new(new Dictionary<string, int> { ["volume"] = _avr }, [new SceneKeyBinding("info", _avr, "menu")], [new SceneExtraKey("EPG", _shield, "home")])), Ct);

        Assert.Equal(_avr, scene.Keys.Groups!["Volume"]);
        Assert.Equal(new SceneKeyBinding("Info", _avr, "Menu"), scene.Keys.Overrides!.Single());
        Assert.Equal("Home", scene.Keys.Extras!.Single().Command);
    }
}
