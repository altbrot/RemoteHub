using System.Collections.Concurrent;
using System.Diagnostics;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Remotes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>Eigene Belegung der Fernbedienung (Schritt 2b): Wirkungen, langer Druck, Anlernen, Prüfung.</summary>
public sealed class RemoteButtonMappingTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private int _avr;
    private int _shield;
    private int _remote;
    private int _scene;
    private readonly ConcurrentQueue<RemoteButtonEvent> _events = new();
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _avr = (await _host.Devices.CreateAsync(new DeviceRequest("AVR", RecordingDriver.TypeName), Ct)).Id;
        _shield = (await _host.Devices.CreateAsync(new DeviceRequest("Shield", RecordingDriver.TypeName), Ct)).Id;
        _remote = (await _host.Remotes.AdoptAsync(new RemoteAdoptRequest(SimulatedInputSource.Identity), Ct)).Id!.Value;
        _scene = (await _host.SceneService.CreateAsync(new SceneRequest(
            "Fernsehen",
            [new SceneDevice(_avr), new SceneDevice(_shield)],
            Keys: new SceneKeys(
                new Dictionary<string, int> { ["Volume"] = _avr, ["Navigation"] = _shield },
                Extras: [new SceneExtraKey("Kontextmenü", _shield, "Menu")])), Ct)).Id;
        _host.Buttons.ButtonPressed += _events.Enqueue;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private SimulatedInputSource Simulated => _host.SimulatedRemote;

    private async Task StartSceneAsync()
    {
        await _host.Scenes.StartSceneAsync(_scene, Ct);
        await WaitUntilAsync(() => !_host.Scenes.Status.Running, "Szene läuft nicht fertig");
        _host.Calls.Clear();
    }

    private Task<RemoteInfo> SetButtonsAsync(params RemoteButtonMapping[] buttons) =>
        _host.Remotes.SetButtonsAsync(_remote, buttons, Ct);

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, message);
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Eigene_Belegung_ersetzt_die_Standardbelegung()
    {
        await SetButtonsAsync(
            new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Extra, Extra: "kontextmenü")),
            new RemoteButtonMapping("KEY_ENTER", RemoteAction.None),
            new RemoteButtonMapping("KEY_UP", RemoteAction.ForKey(StandardCommands.Down)));
        await StartSceneAsync();

        await Simulated.PressAsync("KEY_C");
        await Simulated.PressAsync("KEY_ENTER");
        await Simulated.PressAsync("KEY_UP");
        await Simulated.PressAsync("KEY_LEFT");

        await WaitUntilAsync(() => _events.Count == 4, "Ereignisse fehlen");
        Assert.Equal(["Shield: Befehl Menu", "Shield: Befehl Down", "Shield: Befehl Left"], _host.Calls.Entries);
        var events = _events.ToArray();
        Assert.Equal(("Kontextmenü", "Shield"), (events[0].Action, events[0].Target));
        Assert.Equal(("Keine Wirkung", (string?)null, (string?)null), (events[1].Action, events[1].Target, events[1].Error));
    }

    [Fact]
    public async Task Langer_Druck_hat_eigene_Wirkung()
    {
        await SetButtonsAsync(new RemoteButtonMapping(
            "KEY_ENTER", RemoteAction.ForKey(StandardCommands.Ok), new RemoteAction(RemoteActionKind.Extra, Extra: "Kontextmenü")));
        await StartSceneAsync();

        // Kurz: wirkt erst beim Loslassen
        Simulated.Send("KEY_ENTER", InputButtonEvent.Pressed);
        await Task.Delay(50, Ct);
        Assert.Empty(_host.Calls.Entries);
        Simulated.Send("KEY_ENTER", InputButtonEvent.Released);
        await WaitUntilAsync(() => _host.Calls.Entries.Count == 1, "Kurzer Druck fehlt");

        // Lang: wirkt nach der Haltezeit einmal, das Loslassen danach nicht mehr
        Simulated.Send("KEY_ENTER", InputButtonEvent.Pressed);
        await Task.Delay(500, Ct);
        Simulated.Send("KEY_ENTER", InputButtonEvent.Released);
        await Task.Delay(100, Ct);

        Assert.Equal(["Shield: Befehl Ok", "Shield: Befehl Menu"], _host.Calls.Entries);
        var events = _events.ToArray();
        Assert.Equal([(false, "OK"), (true, "Kontextmenü")], events.Select(e => (e.Long, e.Action)));
    }

    [Fact]
    public async Task Abziehen_waehrend_langem_Druck_loest_nichts_aus()
    {
        await SetButtonsAsync(new RemoteButtonMapping("KEY_ENTER", RemoteAction.ForKey(StandardCommands.Ok), RemoteAction.AllOff));
        await StartSceneAsync();

        Simulated.Send("KEY_ENTER", InputButtonEvent.Pressed);
        await Task.Delay(50, Ct);
        Simulated.Connected = false;
        await Task.Delay(400, Ct);

        Assert.Empty(_host.Calls.Entries);
        Assert.Equal(_scene, _host.Scenes.Status.ActiveSceneId);
    }

    [Fact]
    public async Task Geraetebefehl_unabhaengig_von_der_Szene_und_mit_Wiederholen()
    {
        await SetButtonsAsync(new RemoteButtonMapping("KEY_F1", new RemoteAction(RemoteActionKind.Command, DeviceId: _avr, Command: "volumeup")));

        // Ohne aktive Szene
        Simulated.Send("KEY_F1", InputButtonEvent.Pressed);
        await Task.Delay(250, Ct);
        Simulated.Send("KEY_F1", InputButtonEvent.Released);
        await Task.Delay(100, Ct);

        Assert.True(_host.Calls.Entries.Count(e => e == "AVR: Befehl VolumeUp") >= 3);
        Assert.Equal(("Lauter", "AVR"), (_events.First().Action, _events.First().Target));
    }

    [Fact]
    public async Task Taste_startet_eine_Szene()
    {
        await SetButtonsAsync(new RemoteButtonMapping("KEY_F2", new RemoteAction(RemoteActionKind.Scene, SceneId: _scene)));

        await Simulated.PressAsync("KEY_F2");

        await WaitUntilAsync(() => _host.Scenes.Status is { ActiveSceneId: not null, Running: false }, "Szene nicht gestartet");
        Assert.Equal(_scene, _host.Scenes.Status.ActiveSceneId);
        await WaitUntilAsync(() => !_events.IsEmpty, "Kein Ereignis");
        Assert.Equal("Szene „Fernsehen“", _events.First().Action);
    }

    [Fact]
    public async Task Fehlende_Zusatztaste_wird_gemeldet()
    {
        await SetButtonsAsync(new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Extra, Extra: "Untertitel")));
        await StartSceneAsync();

        await Simulated.PressAsync("KEY_C");

        await WaitUntilAsync(() => !_events.IsEmpty, "Kein Ereignis");
        Assert.Equal("Die Szene „Fernsehen“ hat keine Zusatztaste „Untertitel“", _events.First().Error);
    }

    [Fact]
    public async Task Belegung_wird_geprueft_und_vereinheitlicht()
    {
        var saved = await SetButtonsAsync(
            new RemoteButtonMapping("key_c", new RemoteAction(RemoteActionKind.Extra, Extra: "  Kontextmenü ", Key: "Ok"), RemoteAction.None),
            new RemoteButtonMapping("scan_0xC0223", RemoteAction.ForKey(StandardCommands.Home)),
            new RemoteButtonMapping("KEY_F1", new RemoteAction(RemoteActionKind.Command, DeviceId: _avr, Command: "MUTE")));

        Assert.Equal(
            [
                new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Extra, Extra: "Kontextmenü")),
                new RemoteButtonMapping("SCAN_0xc0223", new RemoteAction(RemoteActionKind.Key, "Home")),
                new RemoteButtonMapping("KEY_F1", new RemoteAction(RemoteActionKind.Command, DeviceId: _avr, Command: "Mute")),
            ],
            saved.Buttons);

        var error = await Assert.ThrowsAsync<ValidationException>(() => SetButtonsAsync(
            new RemoteButtonMapping("KEY_GIBTSNICHT", RemoteAction.None),
            new RemoteButtonMapping("KEY_A", new RemoteAction(RemoteActionKind.Key, "Rakete")),
            new RemoteButtonMapping("KEY_a", RemoteAction.None),
            new RemoteButtonMapping("KEY_B", new RemoteAction(RemoteActionKind.Extra, Extra: " ")),
            new RemoteButtonMapping("KEY_D", new RemoteAction(RemoteActionKind.Command, DeviceId: 999, Command: "Ok")),
            new RemoteButtonMapping("KEY_E", new RemoteAction(RemoteActionKind.Command, DeviceId: _avr, Command: "Rakete")),
            new RemoteButtonMapping("KEY_F", RemoteAction.None, new RemoteAction(RemoteActionKind.Scene, SceneId: 999))));
        Assert.Equal(
            ["Buttons[0].Button", "Buttons[1].Press.Key", "Buttons[2].Button", "Buttons[3].Press.Extra",
             "Buttons[4].Press.DeviceId", "Buttons[5].Press.Command", "Buttons[6].Hold.SceneId"],
            error.Errors.Keys.Order());
        // Gespeichert bleibt die vorige Belegung
        Assert.Equal(3, Assert.Single(await _host.Remotes.ListAsync(Ct), r => r.Id == _remote).Buttons.Count);
        await Assert.ThrowsAsync<RemoteNotFoundException>(() => _host.Remotes.SetButtonsAsync(999, [], Ct));
    }

    [Fact]
    public async Task Belegung_bleibt_nach_Neustart()
    {
        await SetButtonsAsync(new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Extra, Extra: "Kontextmenü")));

        _host = await _host.RestartAsync();
        await _host.Scenes.StartSceneAsync(_scene, Ct);
        await WaitUntilAsync(() => !_host.Scenes.Status.Running, "Szene läuft nicht fertig");
        _host.Calls.Clear();
        await _host.SimulatedRemote.PressAsync("KEY_C");

        await WaitUntilAsync(() => _host.Calls.Entries.Count == 1, "Taste kommt nicht an");
        Assert.Equal(["Shield: Befehl Menu"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Anlernen_liefert_die_Taste_ohne_sie_auszufuehren()
    {
        await StartSceneAsync();

        var learning = _host.Remotes.LearnAsync(_remote, TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(50, Ct);
        await Simulated.PressAsync("KEY_VOLUMEUP");
        var result = await learning;
        await Simulated.PressAsync("KEY_VOLUMEDOWN");

        Assert.Equal(new RemoteLearnResponse(true, "KEY_VOLUMEUP"), result);
        await WaitUntilAsync(() => _host.Calls.Entries.Count == 1, "Nach dem Anlernen wirken Tasten wieder");
        Assert.Equal(["AVR: Befehl VolumeDown"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Anlernen_ohne_Taste_und_neues_Anlernen()
    {
        Assert.Equal(new RemoteLearnResponse(false), await _host.Remotes.LearnAsync(_remote, TimeSpan.FromMilliseconds(100), Ct));

        var first = _host.Remotes.LearnAsync(_remote, TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(50, Ct);
        var second = _host.Remotes.LearnAsync(_remote, TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(50, Ct);
        await Simulated.PressAsync("KEY_F5");

        Assert.Equal(new RemoteLearnResponse(false), await first);
        Assert.Equal(new RemoteLearnResponse(true, "KEY_F5"), await second);

        await _host.Remotes.UpdateAsync(_remote, new RemoteUpdateRequest("Rii", Enabled: false), Ct);
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => _host.Remotes.LearnAsync(_remote, TimeSpan.FromSeconds(1), Ct));
    }
}
