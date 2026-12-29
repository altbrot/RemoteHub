using System.Collections.Concurrent;
using System.Diagnostics;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Remotes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>Physische Fernbedienung (simuliert): verwenden, Tasten über die Szene, Halten, Ein/Aus, Abziehen.</summary>
public sealed class PhysicalRemoteTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private int _avr;
    private int _shield;
    private readonly ConcurrentQueue<RemoteButtonEvent> _events = new();
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _avr = (await _host.Devices.CreateAsync(new DeviceRequest("AVR", RecordingDriver.TypeName), Ct)).Id;
        _shield = (await _host.Devices.CreateAsync(new DeviceRequest("Shield", RecordingDriver.TypeName), Ct)).Id;
        _host.Buttons.ButtonPressed += _events.Enqueue;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private SimulatedInputSource Simulated => _host.SimulatedRemote;

    private async Task<RemoteInfo> AdoptAsync() =>
        await _host.Remotes.AdoptAsync(new RemoteAdoptRequest(SimulatedInputSource.Identity), Ct);

    /// <summary>Szene mit Lautstärke → AVR, Steuerkreuz → Shield starten und abwarten; danach ist das Protokoll leer.</summary>
    private async Task StartSceneAsync()
    {
        var scene = await _host.SceneService.CreateAsync(new SceneRequest(
            "Fernsehen",
            [new SceneDevice(_avr), new SceneDevice(_shield)],
            Keys: new SceneKeys(new Dictionary<string, int> { ["Volume"] = _avr, ["Navigation"] = _shield })), Ct);
        await _host.Scenes.StartSceneAsync(scene.Id, Ct);
        await WaitUntilAsync(() => !_host.Scenes.Status.Running, "Szene läuft nicht fertig");
        _host.Calls.Clear();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, message);
            await Task.Delay(10);
        }
    }

    private int Count(string entry) => _host.Calls.Entries.Count(e => e == entry);

    [Fact]
    public async Task Erkannte_Fernbedienung_erscheint_ohne_Id()
    {
        var remotes = await _host.Remotes.ListAsync(Ct);

        var remote = Assert.Single(remotes);
        Assert.Null(remote.Id);
        Assert.Equal(SimulatedInputSource.Identity, remote.Identity);
        Assert.Equal("Testfernbedienung", remote.Name);
        Assert.Equal("USB", remote.Bus);
        Assert.True(remote.Connected);
        Assert.False(remote.Enabled);
        Assert.Equal(2, remote.Interfaces.Count);
        Assert.False(Simulated.Active);
    }

    [Fact]
    public async Task Verwenden_belegt_und_Tasten_gehen_ueber_die_Szene()
    {
        var remote = await AdoptAsync();
        await StartSceneAsync();

        Assert.NotNull(remote.Id);
        Assert.True(remote.Enabled);
        Assert.True(Simulated.Active);
        await Simulated.PressAsync("KEY_VOLUMEUP");
        await Simulated.PressAsync("KEY_UP");
        await Simulated.PressAsync("KEY_ENTER");
        await Simulated.PressAsync("BTN_RIGHT");

        await WaitUntilAsync(() => _host.Calls.Entries.Count == 4, "Tasten kommen nicht an");
        Assert.Equal(["AVR: Befehl VolumeUp", "Shield: Befehl Up", "Shield: Befehl Ok", "Shield: Befehl Back"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Ereignis_meldet_Ziel_oder_Grund()
    {
        var remote = await AdoptAsync();

        await Simulated.PressAsync("KEY_VOLUMEUP");
        await Simulated.PressAsync("KEY_PROG1");
        await WaitUntilAsync(() => _events.Count == 2, "Keine Ereignisse");
        await StartSceneAsync();
        await Simulated.PressAsync("KEY_VOLUMEDOWN");
        await WaitUntilAsync(() => _events.Count == 3, "Kein Ereignis mit Szene");

        var events = _events.ToArray();
        Assert.Equal(("KEY_VOLUMEUP", "Lauter", (string?)null, "Keine Szene aktiv"), (events[0].Button, events[0].Action, events[0].Target, events[0].Error));
        Assert.Equal(("KEY_PROG1", (string?)null, "Taste nicht belegt"), (events[1].Button, events[1].Action, events[1].Error));
        Assert.Equal(("KEY_VOLUMEDOWN", "Leiser", "AVR", (string?)null), (events[2].Button, events[2].Action, events[2].Target, events[2].Error));
        Assert.All(events, e => Assert.Equal((remote.Id!.Value, "Testfernbedienung"), (e.RemoteId, e.Remote)));
    }

    [Fact]
    public async Task Halten_wiederholt_bis_zum_Loslassen()
    {
        await AdoptAsync();
        await StartSceneAsync();

        Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.Pressed);
        // Wiederholungen des Kernels zählen nicht, der Hub wiederholt selbst
        for (var i = 0; i < 5; i++)
        {
            Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.AutoRepeat);
        }
        await Task.Delay(350, Ct);
        Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.Released);
        await Task.Delay(50, Ct);
        var afterRelease = Count("AVR: Befehl VolumeUp");
        await Task.Delay(200, Ct);

        // 1 sofort, ab 100 ms alle 30 ms: in 350 ms deutlich mehr als 3
        Assert.InRange(afterRelease, 4, 12);
        Assert.Equal(afterRelease, Count("AVR: Befehl VolumeUp"));
    }

    [Fact]
    public async Task Nicht_wiederholbare_Taste_wirkt_einmal()
    {
        await AdoptAsync();
        await StartSceneAsync();

        Simulated.Send("KEY_ENTER", InputButtonEvent.Pressed);
        Simulated.Send("KEY_ENTER", InputButtonEvent.AutoRepeat);
        await Task.Delay(300, Ct);
        Simulated.Send("KEY_ENTER", InputButtonEvent.Released);
        await Task.Delay(50, Ct);

        Assert.Equal(["Shield: Befehl Ok"], _host.Calls.Entries);
    }

    [Fact]
    public async Task Wiederholung_wartet_auf_langsames_Geraet()
    {
        await _host.Devices.UpdateAsync(_avr, new DeviceRequest("AVR", RecordingDriver.TypeName, new Dictionary<string, string> { ["delayMs"] = "200" }), Ct);
        await AdoptAsync();
        await StartSceneAsync();

        Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.Pressed);
        await Task.Delay(500, Ct);
        Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.Released);
        await Task.Delay(500, Ct);

        // Befehle bei 0, 200, 400 ms; nach dem Loslassen läuft der letzte noch zu Ende, dann ist Schluss
        Assert.InRange(Count("AVR: Befehl VolumeUp"), 2, 3);
    }

    [Fact]
    public async Task Ein_Aus_Taste_schaltet_alles_aus()
    {
        await AdoptAsync();
        await StartSceneAsync();
        Assert.NotNull(_host.Scenes.Status.ActiveSceneId);

        await Simulated.PressAsync("KEY_POWER");

        await WaitUntilAsync(() => _host.Scenes.Status is { ActiveSceneId: null, Running: false }, "Nicht ausgeschaltet");
        Assert.Contains("AVR: Aus", _host.Calls.Entries);
        Assert.Contains("Shield: Aus", _host.Calls.Entries);
    }

    [Fact]
    public async Task Ausgeschaltet_wird_nicht_belegt()
    {
        var remote = await AdoptAsync();

        var off = await _host.Remotes.UpdateAsync(remote.Id!.Value, new RemoteUpdateRequest("Rii", Enabled: false), Ct);
        Assert.False(Simulated.Active);
        Assert.False(off.Enabled);
        Assert.Equal("Rii", off.Name);
        Assert.False(Simulated.Send("KEY_UP", InputButtonEvent.Pressed));

        await _host.Remotes.UpdateAsync(remote.Id!.Value, new RemoteUpdateRequest("Rii", Enabled: true), Ct);
        Assert.True(Simulated.Active);
    }

    [Fact]
    public async Task Abziehen_beendet_das_Halten()
    {
        await AdoptAsync();
        await StartSceneAsync();

        Simulated.Send("KEY_VOLUMEUP", InputButtonEvent.Pressed);
        await Task.Delay(200, Ct);
        // Das Loslassen kommt nie an
        Simulated.Connected = false;
        await Task.Delay(50, Ct);
        var afterUnplug = Count("AVR: Befehl VolumeUp");
        await Task.Delay(200, Ct);

        Assert.Equal(afterUnplug, Count("AVR: Befehl VolumeUp"));
        var remote = Assert.Single(await _host.Remotes.ListAsync(Ct));
        Assert.False(remote.Connected);
        Assert.NotNull(remote.Id);
        Assert.Empty(remote.Interfaces);
    }

    [Fact]
    public async Task Bleibt_nach_Neustart_in_Verwendung()
    {
        var remote = await AdoptAsync();
        await _host.Remotes.UpdateAsync(remote.Id!.Value, new RemoteUpdateRequest("Rii i25", Enabled: true), Ct);

        _host = await _host.RestartAsync();

        var reloaded = Assert.Single(await _host.Remotes.ListAsync(Ct));
        Assert.Equal((remote.Id, "Rii i25", true), (reloaded.Id, reloaded.Name, reloaded.Enabled));
        Assert.True(_host.SimulatedRemote.Active);
    }

    [Fact]
    public async Task Nicht_mehr_verwenden_gibt_frei()
    {
        var remote = await AdoptAsync();

        await _host.Remotes.DeleteAsync(remote.Id!.Value, Ct);

        Assert.False(Simulated.Active);
        var detected = Assert.Single(await _host.Remotes.ListAsync(Ct));
        Assert.Null(detected.Id);
        await Assert.ThrowsAsync<RemoteNotFoundException>(() => _host.Remotes.DeleteAsync(remote.Id!.Value, Ct));
    }

    [Fact]
    public async Task Eingaben_werden_geprueft()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _host.Remotes.AdoptAsync(new RemoteAdoptRequest("usb:dead:beef"), Ct));
        var remote = await AdoptAsync();
        await Assert.ThrowsAsync<ValidationException>(() => _host.Remotes.UpdateAsync(remote.Id!.Value, new RemoteUpdateRequest("  ", true), Ct));
        await Assert.ThrowsAsync<RemoteNotFoundException>(() => _host.Remotes.UpdateAsync(999, new RemoteUpdateRequest("x", true), Ct));

        // Zweimal verwenden ist kein Fehler
        var again = await AdoptAsync();
        Assert.Equal(remote.Id, again.Id);
    }
}
