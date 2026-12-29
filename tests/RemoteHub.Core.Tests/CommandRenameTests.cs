using System.Collections.Concurrent;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Scenes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>
/// Befehle mit neuer Kennung nach geänderten Einstellungen, z. B. an der Bluetooth-Tastatur „c=Kontextmenü“ →
/// „h=Kontextmenü“: Szenen und Fernbedienungen folgen, wenn die Beschriftung gleich bleibt.
/// </summary>
public sealed class CommandRenameTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private int _keyboard;
    private int _scene;
    private int _remote;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _keyboard = (await _host.Devices.CreateAsync(Keyboard("c=Kontextmenü, e=EPG"), Ct)).Id;
        _scene = (await _host.SceneService.CreateAsync(new SceneRequest(
            "Fernsehen",
            [new SceneDevice(_keyboard)],
            Steps: [new SceneStep(SceneStepKind.Command, _keyboard, "Key_c")],
            Keys: new SceneKeys(
                Overrides: [new SceneKeyBinding("Info", _keyboard, "Key_e")],
                Extras: [new SceneExtraKey("Kontextmenü", _keyboard, "Key_c")])), Ct)).Id;
        _remote = (await _host.Remotes.AdoptAsync(new RemoteAdoptRequest(SimulatedInputSource.Identity), Ct)).Id!.Value;
        await _host.Remotes.SetButtonsAsync(_remote,
        [
            new RemoteButtonMapping("KEY_F1",
                new RemoteAction(RemoteActionKind.Command, DeviceId: _keyboard, Command: "Key_c"),
                new RemoteAction(RemoteActionKind.Command, DeviceId: _keyboard, Command: "Key_e")),
        ], Ct);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static DeviceRequest Keyboard(string keys) =>
        new("Tastatur", RecordingDriver.TypeName, new Dictionary<string, string> { ["keys"] = keys });

    private async Task StartSceneAsync()
    {
        await _host.Scenes.StartSceneAsync(_scene, Ct);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (_host.Scenes.Status.Running || _host.Scenes.Status.ActiveSceneId != _scene)
        {
            Assert.True(DateTime.UtcNow < until, "Szene läuft nicht fertig");
            await Task.Delay(10, Ct);
        }
        _host.Calls.Clear();
    }

    [Fact]
    public void Gleiche_Beschriftung_mit_neuer_Kennung_ist_umbenannt()
    {
        var renames = CommandRenames.Find(
            [new("Key_c", "Kontextmenü"), new("Key_e", "EPG"), new("Key_x", "x")],
            [new("Key_h", " kontextmenü "), new("Key_e", "EPG"), new("Key_y", "y")]);

        Assert.Equal(new Dictionary<string, string> { ["Key_c"] = "Key_h" }, renames);
    }

    [Fact]
    public void Mehrdeutige_Beschriftung_wird_nicht_umbenannt()
    {
        Assert.Empty(CommandRenames.Find(
            [new("Key_c", "Menü")],
            [new("Key_h", "Menü"), new("Key_m", "Menü")]));
        Assert.Empty(CommandRenames.Find(
            [new("Key_c", "Menü"), new("Key_d", "Menü")],
            [new("Key_h", "Menü")]));
        Assert.Empty(CommandRenames.Find([new("Key_c", "Menü")], [new("Key_C", "Anders")]));
    }

    [Fact]
    public async Task Szene_und_Fernbedienung_folgen_dem_neuen_Buchstaben()
    {
        await _host.Devices.UpdateAsync(_keyboard, Keyboard("h=kontextmenü, e=EPG"), Ct);

        var scene = await _host.SceneService.GetAsync(_scene, Ct);
        Assert.Equal("Key_h", Assert.Single(scene.Steps).Command);
        Assert.Equal("Key_h", Assert.Single(scene.Keys.Extras!).Command);
        Assert.Equal("Key_e", Assert.Single(scene.Keys.Overrides!).Command);
        var mapping = Assert.Single((await _host.Remotes.ListAsync(Ct)).Single(r => r.Id == _remote).Buttons);
        Assert.Equal(("Key_h", "Key_e"), (mapping.Press.Command, mapping.Hold!.Command));

        // Der Zwischenspeicher der aktiven Szene ist geleert, die Taste schickt den neuen Buchstaben
        await StartSceneAsync();
        await _host.Remote.PressExtraAsync("Kontextmenü", Ct);
        Assert.Equal(["Tastatur: Befehl Key_h"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Entfernter_Befehl_meldet_wo_er_noch_verwendet_wird()
    {
        await StartSceneAsync();
        await _host.Devices.UpdateAsync(_keyboard, Keyboard("h=Channels"), Ct);

        var error = await Assert.ThrowsAsync<RemoteKeyNotAssignedException>(() => _host.Remote.PressExtraAsync("Kontextmenü", Ct));
        Assert.Equal("Die Zusatztaste „Kontextmenü“ der Szene „Fernsehen“ ist auf „Key_c“ gelegt, das kennt Tastatur nicht mehr. Bitte die Szene anpassen.", error.Message);
        error = await Assert.ThrowsAsync<RemoteKeyNotAssignedException>(() => _host.Remote.PressAsync("Info", Ct));
        Assert.Contains("„Key_e“", error.Message);
        Assert.Equal("Key_c", Assert.Single((await _host.SceneService.GetAsync(_scene, Ct)).Keys.Extras!).Command);

        var events = new ConcurrentQueue<RemoteButtonEvent>();
        _host.Buttons.ButtonPressed += events.Enqueue;
        await _host.SimulatedRemote.PressAsync("KEY_F1");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (events.IsEmpty)
        {
            Assert.True(DateTime.UtcNow < until, "Kein Ereignis");
            await Task.Delay(10, Ct);
        }
        Assert.Equal("Die Taste ist auf „Key_c“ gelegt, das kennt Tastatur nicht mehr. Bitte die Belegung anpassen.", Assert.Single(events).Error);
        Assert.Empty(_host.Calls.Entries);
    }
}
