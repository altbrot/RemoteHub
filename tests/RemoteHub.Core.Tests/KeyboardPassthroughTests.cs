using System.Collections.Concurrent;
using System.Diagnostics;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Remotes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>Tasten einer Tastatur an der Fernbedienung (Buchstaben …) gehen unverändert an die Tastatur der Szene.</summary>
public sealed class KeyboardPassthroughTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private int _keyboard;
    private int _shield;
    private int _remote;
    private int _scene;
    private readonly ConcurrentQueue<RemoteButtonEvent> _events = new();
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _keyboard = (await _host.Devices.CreateAsync(new DeviceRequest("Tastatur", RecordingDriver.TypeName,
            new Dictionary<string, string> { ["keyboard"] = "true" }), Ct)).Id;
        _shield = (await _host.Devices.CreateAsync(new DeviceRequest("Shield", RecordingDriver.TypeName), Ct)).Id;
        _remote = (await _host.Remotes.AdoptAsync(new RemoteAdoptRequest(SimulatedInputSource.Identity), Ct)).Id!.Value;
        _scene = (await _host.SceneService.CreateAsync(new SceneRequest(
            "Fernsehen",
            [new SceneDevice(_shield)],
            Keys: new SceneKeys(new Dictionary<string, int> { ["Navigation"] = _shield }, Keyboard: _keyboard)), Ct)).Id;
        _host.Buttons.ButtonPressed += _events.Enqueue;
        await _host.Scenes.StartSceneAsync(_scene, Ct);
        await WaitUntilAsync(() => !_host.Scenes.Status.Running, "Szene läuft nicht fertig");
        _host.Calls.Clear();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private SimulatedInputSource Simulated => _host.SimulatedRemote;

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, message);
            await Task.Delay(10);
        }
    }

    private async Task<RemoteButtonEvent[]> EventsAsync(int count)
    {
        await WaitUntilAsync(() => _events.Count >= count, $"{count} Ereignisse erwartet, {_events.Count} gekommen");
        // Kurz warten, ob noch mehr kommt
        await Task.Delay(50, Ct);
        return [.. _events];
    }

    [Fact]
    public void Tastennamen_entsprechen_den_HID_Usages()
    {
        Assert.Equal((ushort)0x04, KeyboardKeys.Usage("KEY_A"));
        Assert.Equal((ushort)0x1D, KeyboardKeys.Usage("KEY_Z"));
        Assert.Equal((ushort)0x1E, KeyboardKeys.Usage("KEY_1"));
        Assert.Equal((ushort)0x27, KeyboardKeys.Usage("KEY_0"));
        Assert.Equal((ushort)0x2C, KeyboardKeys.Usage("KEY_SPACE"));
        Assert.Equal((ushort)0x31, KeyboardKeys.Usage("KEY_BACKSLASH"));
        Assert.Equal((ushort)0x33, KeyboardKeys.Usage("KEY_SEMICOLON"));
        Assert.Equal((ushort)0x38, KeyboardKeys.Usage("KEY_SLASH"));
        Assert.Equal((ushort)0x45, KeyboardKeys.Usage("KEY_F12"));
        Assert.Equal((ushort)0x52, KeyboardKeys.Usage("KEY_UP"));
        Assert.Equal((ushort)0x58, KeyboardKeys.Usage("KEY_KPENTER"));
        Assert.Equal((ushort)0x62, KeyboardKeys.Usage("KEY_KP0"));
        Assert.Equal((ushort)0x65, KeyboardKeys.Usage("KEY_COMPOSE"));
        Assert.Null(KeyboardKeys.Usage("KEY_VOLUMEUP"));
        Assert.Null(KeyboardKeys.Usage("KEY_LEFTSHIFT"));
        Assert.Equal(KeyboardModifiers.RightAlt, KeyboardKeys.Modifier("KEY_RIGHTALT"));
        Assert.Equal("Strg+Umschalt+A", KeyboardKeys.Describe("KEY_A", KeyboardModifiers.LeftShift | KeyboardModifiers.RightCtrl));
        Assert.Equal("Leertaste", KeyboardKeys.Describe("KEY_SPACE", KeyboardModifiers.None));
    }

    [Fact]
    public async Task Buchstaben_gehen_an_die_Tastatur_mit_Umschalttaste()
    {
        await Simulated.PressAsync("KEY_H");
        Simulated.Send("KEY_LEFTSHIFT", InputButtonEvent.Pressed);
        await Simulated.PressAsync("KEY_A");
        Simulated.Send("KEY_LEFTSHIFT", InputButtonEvent.Released);
        await Simulated.PressAsync("KEY_SPACE");

        var events = await EventsAsync(3);
        Assert.Equal(["Tastatur: Taste 0x0b", "Tastatur: Taste 0x04 mit LeftShift", "Tastatur: Taste 0x2c"], _host.Calls.Entries);
        // Die Umschalttaste selbst löst nichts aus und erscheint nicht
        Assert.Equal(["KEY_H", "KEY_A", "KEY_SPACE"], events.Select(e => e.Button));
        Assert.Equal(("Umschalt+A", "Tastatur", (string?)null), (events[1].Action, events[1].Target, events[1].Error));
    }

    [Fact]
    public async Task Mit_Umschalttaste_gehen_auch_belegte_Tasten_an_die_Tastatur()
    {
        await Simulated.PressAsync("KEY_UP");
        Simulated.Send("KEY_RIGHTSHIFT", InputButtonEvent.Pressed);
        await Simulated.PressAsync("KEY_UP");
        await Simulated.PressAsync("KEY_1");
        Simulated.Send("KEY_RIGHTSHIFT", InputButtonEvent.Released);

        await EventsAsync(3);
        Assert.Equal(["Shield: Befehl Up", "Tastatur: Taste 0x52 mit RightShift", "Tastatur: Taste 0x1e mit RightShift"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Eigene_Belegung_geht_vor()
    {
        await _host.Remotes.SetButtonsAsync(_remote,
        [
            new RemoteButtonMapping("KEY_A", RemoteAction.None),
            new RemoteButtonMapping("KEY_ESC", RemoteAction.Keyboard),
        ], Ct);

        Simulated.Send("KEY_LEFTSHIFT", InputButtonEvent.Pressed);
        await Simulated.PressAsync("KEY_A");
        Simulated.Send("KEY_LEFTSHIFT", InputButtonEvent.Released);
        await Simulated.PressAsync("KEY_ESC");

        await EventsAsync(2);
        Assert.Equal(["Tastatur: Taste 0x29"], _host.Calls.Entries);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            _host.Remotes.SetButtonsAsync(_remote, [new RemoteButtonMapping("KEY_POWER", RemoteAction.Keyboard)], Ct));
        Assert.Contains("Buttons[0].Press", error.Errors.Keys);
    }

    [Fact]
    public async Task Gehaltene_Taste_wiederholt()
    {
        await Simulated.PressAsync("KEY_BACKSPACE", TimeSpan.FromMilliseconds(300));

        await EventsAsync(1);
        await Task.Delay(100, Ct);
        Assert.True(_host.Calls.Entries.Count >= 3, string.Join(", ", _host.Calls.Entries));
        Assert.All(_host.Calls.Entries, entry => Assert.Equal("Tastatur: Taste 0x2a", entry));
    }

    [Fact]
    public async Task Abziehen_vergisst_die_Umschalttaste()
    {
        Simulated.Send("KEY_LEFTSHIFT", InputButtonEvent.Pressed);
        Simulated.Connected = false;
        Simulated.Connected = true;
        await Simulated.PressAsync("KEY_B");

        await EventsAsync(1);
        Assert.Equal(["Tastatur: Taste 0x05"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Ohne_Tastatur_in_der_Szene_ist_die_Taste_nicht_belegt()
    {
        var scene = await _host.SceneService.GetAsync(_scene, Ct);
        await _host.SceneService.UpdateAsync(_scene, new SceneRequest(scene.Name, scene.Devices, scene.Steps, scene.Icon,
            scene.Keys with { Keyboard = null }), Ct);

        await Simulated.PressAsync("KEY_A");

        var events = await EventsAsync(1);
        Assert.Equal("Taste nicht belegt, die Szene „Fernsehen“ hat kein Gerät für die Tastatur", events[0].Error);
        Assert.Empty(_host.Calls.Entries);
    }

    [Fact]
    public async Task Tastatur_der_Szene_muss_Tastatureingaben_annehmen()
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() => _host.SceneService.CreateAsync(new SceneRequest(
            "Kodi", [], Keys: new SceneKeys(Keyboard: _shield)), Ct));
        Assert.Equal(["Shield nimmt keine Tastatureingaben an"], error.Errors["Keys.Keyboard"]);
    }
}
