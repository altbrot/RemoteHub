using System.Diagnostics;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Tests;

/// <summary>Szenen anlegen und ablaufen lassen, mit protokollierenden Testgeräten (<see cref="RecordingDriver"/>).</summary>
public sealed class SceneTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await CoreHost.StartAsync();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private async Task<int> DeviceAsync(string name, Dictionary<string, string>? settings = null) =>
        (await _host.Devices.CreateAsync(new DeviceRequest(name, RecordingDriver.TypeName, settings), Ct)).Id;

    private Task<SceneInfo> SceneAsync(string name, params SceneDevice[] devices) =>
        _host.SceneService.CreateAsync(new SceneRequest(name, devices), Ct);

    private DeviceState State(int id) => _host.Manager.Get(id).State;

    /// <summary>Startet und wartet, bis der Ablauf fertig ist.</summary>
    private async Task<SceneStatus> RunAsync(int? sceneId)
    {
        _ = sceneId is { } id ? await _host.Scenes.StartSceneAsync(id, Ct) : await _host.Scenes.TurnOffAsync(Ct);
        return await FinishedAsync();
    }

    private async Task<SceneStatus> FinishedAsync()
    {
        var watch = Stopwatch.StartNew();
        while (_host.Scenes.Status.Running)
        {
            Assert.True(watch.ElapsedMilliseconds < 10_000, "Ablauf wird nicht fertig");
            await Task.Delay(20, Ct);
        }
        return _host.Scenes.Status;
    }

    private static SceneTask TaskOf(SceneStatus status, string device, string action) =>
        status.Tasks.Single(t => t.Device == device && t.Action.StartsWith(action, StringComparison.Ordinal));

    [Fact]
    public async Task Szene_schaltet_ein_setzt_Eingang_und_Lautstaerke_und_schaltet_andere_aus()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var other = await DeviceAsync("Beamer");
        await _host.Manager.Get(other).SetPowerAsync(true, Ct);
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr, "B", 25), new SceneDevice(tv, "C"));
        _host.Calls.Clear();

        var status = await RunAsync(scene.Id);

        Assert.Equal(scene.Id, status.ActiveSceneId);
        Assert.False(status.HasErrors);
        Assert.All(status.Tasks, t => Assert.Equal(SceneTaskState.Done, t.State));
        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, "B", 25, false), State(avr));
        Assert.Equal(PowerState.On, State(tv).Power);
        Assert.Equal("C", State(tv).Input);
        Assert.Equal(PowerState.Off, State(other).Power);
        Assert.Equal(
            ["AVR: Ein", "AVR: Eingang B", "AVR: Lautstärke 25", "Beamer: Aus", "TV: Ein", "TV: Eingang C"],
            _host.Calls.Entries.Order(StringComparer.Ordinal));
        Assert.Equal("Eingang B", TaskOf(status, "AVR", "Eingang").Action);
        Assert.Equal("Lautstärke 25", TaskOf(status, "AVR", "Lautstärke").Action);
    }

    [Fact]
    public async Task Szenenwechsel_schaltet_nur_was_sich_unterscheidet()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var tvScene = await SceneAsync("Fernsehen", new SceneDevice(avr, "B", 25), new SceneDevice(tv, "C"));
        var music = await SceneAsync("Musik", new SceneDevice(avr, "A", 25));
        await RunAsync(tvScene.Id);
        _host.Calls.Clear();

        var status = await RunAsync(music.Id);

        Assert.Equal(["AVR: Eingang A", "TV: Aus"], _host.Calls.Entries.Order(StringComparer.Ordinal));
        Assert.Equal(2, status.Tasks.Count);
        Assert.Equal(music.Id, status.ActiveSceneId);
    }

    [Fact]
    public async Task Wartet_bis_das_Geraet_nach_dem_Einschalten_bereit_ist()
    {
        // Wie der LG: nach dem Einschalten erst nach einer Weile verbunden, vorher kein Eingangswechsel
        var tv = await DeviceAsync("TV", new() { ["readyMs"] = "300" });
        var scene = await SceneAsync("Fernsehen", new SceneDevice(tv, "C"));

        var status = await RunAsync(scene.Id);

        Assert.False(status.HasErrors);
        Assert.Equal("C", State(tv).Input);
        Assert.Equal(ConnectionState.Connected, State(tv).Connection);
    }

    [Fact]
    public async Task Fehler_bei_einem_Geraet_haelt_die_anderen_nicht_auf()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV", new() { ["fail"] = "true" });
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr, "B"), new SceneDevice(tv, "C"));

        var status = await RunAsync(scene.Id);

        Assert.True(status.HasErrors);
        Assert.Equal(SceneTaskState.Failed, TaskOf(status, "TV", "Einschalten").State);
        Assert.Contains("antwortet nicht", TaskOf(status, "TV", "Einschalten").Message);
        Assert.Equal(SceneTaskState.Skipped, TaskOf(status, "TV", "Eingang").State);
        Assert.Equal(SceneTaskState.Done, TaskOf(status, "AVR", "Eingang").State);
        Assert.Equal(scene.Id, status.ActiveSceneId);
    }

    [Fact]
    public async Task Nicht_erreichbares_Geraet_wird_beim_Ausschalten_uebersprungen()
    {
        var avr = await DeviceAsync("AVR");
        var shield = await DeviceAsync("Shield", new() { ["offline"] = "true" });
        var scene = await SceneAsync("Radio", new SceneDevice(avr));
        _host.Calls.Clear();

        var status = await RunAsync(scene.Id);

        Assert.False(status.HasErrors);
        var skipped = status.Tasks.Single(t => t.DeviceId == shield);
        Assert.Equal(SceneTaskState.Skipped, skipped.State);
        Assert.Equal("nicht erreichbar", skipped.Message);
        Assert.DoesNotContain(_host.Calls.Entries, e => e.StartsWith("Shield", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Neue_Szene_bricht_den_laufenden_Ablauf_ab()
    {
        var avr = await DeviceAsync("AVR", new() { ["delayMs"] = "500" });
        var first = await SceneAsync("Fernsehen", new SceneDevice(avr, "B"));
        var second = await SceneAsync("Musik", new SceneDevice(avr, "C"));

        await _host.Scenes.StartSceneAsync(first.Id, Ct);
        await Task.Delay(100, Ct);
        var status = await RunAsync(second.Id);

        Assert.Equal(second.Id, status.ActiveSceneId);
        Assert.Equal(second.Id, status.TargetSceneId);
        Assert.False(status.HasErrors);
        Assert.Equal("C", State(avr).Input);
        Assert.DoesNotContain("AVR: Eingang B", _host.Calls.Entries);
    }

    [Fact]
    public async Task Aus_schaltet_alles_aus_und_beendet_die_Szene()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr), new SceneDevice(tv));
        await RunAsync(scene.Id);

        var status = await RunAsync(null);

        Assert.Null(status.ActiveSceneId);
        Assert.Null(status.TargetSceneId);
        Assert.Equal(PowerState.Off, State(avr).Power);
        Assert.Equal(PowerState.Off, State(tv).Power);
    }

    [Fact]
    public async Task Zusaetzliche_Schritte_laufen_nach_den_Geraeten()
    {
        var avr = await DeviceAsync("AVR");
        var scene = await _host.SceneService.CreateAsync(new SceneRequest("Fernsehen", [new SceneDevice(avr, "B")],
            [new SceneStep(SceneStepKind.Delay, DelayMs: 50), new SceneStep(SceneStepKind.Command, avr, "home")]), Ct);
        _host.Calls.Clear();

        var status = await RunAsync(scene.Id);

        Assert.Equal(["AVR: Ein", "AVR: Eingang B", "AVR: Befehl Home"], _host.Calls.Entries);
        Assert.Equal(["Einschalten", "Eingang B", "Warten 50 ms", "Home"], status.Tasks.Select(t => t.Action));
        Assert.Equal(SceneStepKind.Command, scene.Steps[1].Kind);
        Assert.Equal("Home", scene.Steps[1].Command);
    }

    [Fact]
    public async Task Endkontrolle_wiederholt_einen_verschluckten_Befehl()
    {
        var avr = await DeviceAsync("AVR", new() { ["swallow"] = "true" });
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr, "B"));

        var status = await RunAsync(scene.Id);

        Assert.Equal("B", State(avr).Input);
        var input = TaskOf(status, "AVR", "Eingang");
        Assert.Equal(SceneTaskState.Done, input.State);
        Assert.Equal("nach Kontrolle wiederholt", input.Message);
        Assert.Equal(2, _host.Calls.Entries.Count(e => e == "AVR: Eingang B"));
    }

    [Fact]
    public async Task Aktive_Szene_bleibt_nach_Neustart_erhalten()
    {
        var avr = await DeviceAsync("AVR");
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr));
        await RunAsync(scene.Id);

        _host = await _host.RestartAsync();

        Assert.Equal(scene.Id, _host.Scenes.Status.ActiveSceneId);
        Assert.False(_host.Scenes.Status.Running);
        Assert.Equal(["Fernsehen"], (await _host.SceneService.ListAsync(Ct)).Select(s => s.Name));
    }

    [Fact]
    public async Task Geloeschte_Szene_ist_nicht_mehr_aktiv()
    {
        var avr = await DeviceAsync("AVR");
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr));
        await RunAsync(scene.Id);

        await _host.SceneService.DeleteAsync(scene.Id, Ct);

        Assert.Null(_host.Scenes.Status.ActiveSceneId);
        await Assert.ThrowsAsync<SceneNotFoundException>(() => _host.Scenes.StartSceneAsync(scene.Id, Ct));
    }

    [Fact]
    public async Task Szene_mit_geloeschtem_Geraet_laeuft_ohne_es()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var scene = await SceneAsync("Fernsehen", new SceneDevice(avr), new SceneDevice(tv));
        await _host.Devices.DeleteAsync(tv, Ct);

        var status = await RunAsync(scene.Id);

        Assert.Equal(SceneTaskState.Skipped, status.Tasks.Single(t => t.DeviceId == tv).State);
        Assert.Equal(PowerState.On, State(avr).Power);
    }

    [Fact]
    public async Task Eingaben_werden_geprueft()
    {
        var avr = await DeviceAsync("AVR");
        await SceneAsync("Fernsehen", new SceneDevice(avr));

        async Task<ValidationException> Invalid(SceneRequest request) =>
            await Assert.ThrowsAsync<ValidationException>(() => _host.SceneService.CreateAsync(request, Ct));

        Assert.Contains("Name", (await Invalid(new SceneRequest("FERNSEHEN", []))).Errors.Keys);
        Assert.Contains("Name", (await Invalid(new SceneRequest("  ", []))).Errors.Keys);
        Assert.Contains("Icon", (await Invalid(new SceneRequest("Kino", [], Icon: "rakete"))).Errors.Keys);
        Assert.Contains("Devices[0]", (await Invalid(new SceneRequest("Kino", [new SceneDevice(999)]))).Errors.Keys);
        Assert.Contains("Devices[1]", (await Invalid(new SceneRequest("Kino", [new SceneDevice(avr), new SceneDevice(avr)]))).Errors.Keys);
        Assert.Contains("Devices[0].Volume", (await Invalid(new SceneRequest("Kino", [new SceneDevice(avr, Volume: 51)]))).Errors.Keys);
        Assert.Contains("Steps[0]", (await Invalid(new SceneRequest("Kino", [], [new SceneStep(SceneStepKind.Delay, DelayMs: 61_000)]))).Errors.Keys);
        Assert.Contains("Steps[0]", (await Invalid(new SceneRequest("Kino", [], [new SceneStep(SceneStepKind.Command, avr, "Fliegen")]))).Errors.Keys);
        Assert.Contains("Steps[0]", (await Invalid(new SceneRequest("Kino", [], [new SceneStep(SceneStepKind.Command, null, "Ok")]))).Errors.Keys);
    }
}
