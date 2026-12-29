using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

/// <summary>Szenen über die REST-API: anlegen, starten, Fortschritt, ausschalten. Mit Testgeräten ohne Hardware.</summary>
public sealed class SceneApiTests : IAsyncLifetime
{
    private readonly HubFactory _factory = new();
    private HttpClient _client = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<DeviceInfo> DeviceAsync(string name) =>
        (await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest(name, "fake"), Ct)).Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;

    private async Task<SceneStatus> FinishedAsync()
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var status = (await _client.GetFromJsonAsync<SceneStatus>("/api/scenes/status", Ct))!;
            if (!status.Running)
            {
                return status;
            }
            Assert.True(watch.ElapsedMilliseconds < 15_000, "Ablauf wird nicht fertig");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task Szene_anlegen_starten_und_ausschalten()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var created = await _client.PostAsJsonAsync("/api/scenes",
            new SceneRequest("Fernsehen", [new SceneDevice(avr.Id, "SAT", 25), new SceneDevice(tv.Id, "HDMI3")], Icon: "tv"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var scene = (await created.Content.ReadFromJsonAsync<SceneInfo>(Ct))!;

        var started = await _client.PostAsync($"/api/scenes/{scene.Id}/start", null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var plan = (await started.Content.ReadFromJsonAsync<SceneStatus>(Ct))!;
        Assert.Equal(scene.Id, plan.TargetSceneId);
        Assert.Contains(plan.Tasks, t => t.Device == "TV" && t.Action == "Eingang HDMI3");

        var status = await FinishedAsync();
        Assert.Equal(scene.Id, status.ActiveSceneId);
        Assert.All(status.Tasks, t => Assert.Equal(SceneTaskState.Done, t.State));
        var devices = (await _client.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Ct))!;
        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, "SAT", 25, false), devices.Single(d => d.Id == avr.Id).State);

        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsync("/api/scenes/off", null, Ct)).StatusCode);
        status = await FinishedAsync();
        Assert.Null(status.ActiveSceneId);
        devices = (await _client.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Ct))!;
        Assert.All(devices, d => Assert.Equal(PowerState.Off, d.State.Power));
    }

    [Fact]
    public async Task Fernbedienung_der_aktiven_Szene()
    {
        var avr = await DeviceAsync("AVR");
        var tv = await DeviceAsync("TV");
        var keys = new SceneKeys(new Dictionary<string, int> { ["Volume"] = avr.Id, ["Navigation"] = tv.Id }, Extras: [new SceneExtraKey("Rot am TV", tv.Id, "Red")]);
        var scene = (await (await _client.PostAsJsonAsync("/api/scenes", new SceneRequest("Fernsehen", [new SceneDevice(avr.Id), new SceneDevice(tv.Id)], Keys: keys), Ct))
            .Content.ReadFromJsonAsync<SceneInfo>(Ct))!;
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/remote/keys/VolumeUp", null, Ct)).StatusCode);

        await _client.PostAsync($"/api/scenes/{scene.Id}/start", null, Ct);
        await FinishedAsync();
        var layout = (await _client.GetFromJsonAsync<RemoteLayout>("/api/remote", Ct))!;
        var pressed = await _client.PostAsync("/api/remote/keys/VolumeUp", null, Ct);
        var extra = await _client.PostAsync("/api/remote/extras/0", null, Ct);
        var unassigned = await _client.PostAsync("/api/remote/keys/PlayPause", null, Ct);

        Assert.Equal("Fernsehen", layout.SceneName);
        Assert.Contains(layout.Keys, k => k.Key == "Up" && k.Device == "TV");
        Assert.Equal(HttpStatusCode.OK, pressed.StatusCode);
        Assert.Equal(avr.Id, (await pressed.Content.ReadFromJsonAsync<RemoteKey>(Ct))!.DeviceId);
        Assert.Equal(HttpStatusCode.OK, extra.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unassigned.StatusCode);
        Assert.Contains("nicht belegt", await unassigned.Content.ReadAsStringAsync(Ct));
        var devices = (await _client.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Ct))!;
        Assert.Equal(20.5m, devices.Single(d => d.Id == avr.Id).State.Volume);
    }

    [Fact]
    public async Task Ungueltige_Szene_liefert_Feldfehler()
    {
        var response = await _client.PostAsJsonAsync("/api/scenes", new SceneRequest("", [new SceneDevice(42)]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"Name\"", body);
        Assert.Contains("\"Devices[0]\"", body);
    }

    [Fact]
    public async Task Unbekannte_Szene_liefert_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/scenes/999/start", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/scenes/999", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/scenes/999", Ct)).StatusCode);
    }

    [Fact]
    public async Task Szene_aendern_und_loeschen()
    {
        var avr = await DeviceAsync("AVR");
        var scene = (await (await _client.PostAsJsonAsync("/api/scenes", new SceneRequest("Musik", [new SceneDevice(avr.Id)]), Ct))
            .Content.ReadFromJsonAsync<SceneInfo>(Ct))!;

        var updated = await _client.PutAsJsonAsync($"/api/scenes/{scene.Id}",
            new SceneRequest("Radio", [new SceneDevice(avr.Id, "SAT")], [new SceneStep(SceneStepKind.Delay, DelayMs: 500)], "radio"), Ct);
        var info = (await updated.Content.ReadFromJsonAsync<SceneInfo>(Ct))!;
        Assert.Equal("Radio", info.Name);
        Assert.Equal("radio", info.Icon);
        Assert.Equal([new SceneStep(SceneStepKind.Delay, DelayMs: 500)], info.Steps);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/scenes/{scene.Id}", Ct)).StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<List<SceneInfo>>("/api/scenes", Ct))!);
    }
}
