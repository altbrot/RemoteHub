using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

/// <summary>Physische Fernbedienungen über die API, mit der simulierten Fernbedienung und Live-Meldungen.</summary>
public sealed class RemotesApiTests : IAsyncLifetime
{
    private const string Identity = "usb:1209:0001";
    private readonly HubFactory _factory = new(simulatedRemote: true);
    private HttpClient _client = null!;
    private HubConnection _hub = null!;
    private readonly Channel<RemoteButtonEvent> _buttons = Channel.CreateUnbounded<RemoteButtonEvent>();
    private int _remotesChanged;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _client = _factory.CreateClient();
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, LiveHubMethods.Path.TrimStart('/')), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            })
            .Build();
        _hub.On<RemoteButtonEvent>(LiveHubMethods.RemoteButton, e => _buttons.Writer.TryWrite(e));
        _hub.On(LiveHubMethods.RemotesChanged, () => Interlocked.Increment(ref _remotesChanged));
        await _hub.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<List<RemoteInfo>> ListAsync() => (await _client.GetFromJsonAsync<List<RemoteInfo>>("/api/remotes", Ct))!;

    [Fact]
    public async Task Erkennen_verwenden_druecken_entfernen()
    {
        var detected = Assert.Single(await ListAsync());
        Assert.Equal((null, Identity, "Testfernbedienung", false, true), (detected.Id, detected.Identity, detected.Name, detected.Enabled, detected.Connected));
        // Nicht verwendet: Tasten werden nicht ausgewertet
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync("/api/remotes/simulated/KEY_UP", null, Ct)).StatusCode);

        var created = await _client.PostAsJsonAsync("/api/remotes", new RemoteAdoptRequest(Identity), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var remote = (await created.Content.ReadFromJsonAsync<RemoteInfo>(Ct))!;
        Assert.NotNull(remote.Id);
        Assert.True(remote.Enabled);

        var pressed = await _client.PostAsync("/api/remotes/simulated/KEY_VOLUMEUP", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, pressed.StatusCode);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var e = await _buttons.Reader.ReadAsync(timeout.Token);
        Assert.Equal((remote.Id!.Value, "KEY_VOLUMEUP", "Lauter", "Keine Szene aktiv"), (e.RemoteId, e.Button, e.Action, e.Error));

        var renamed = await _client.PutAsJsonAsync($"/api/remotes/{remote.Id}", new RemoteUpdateRequest("Rii i25", true), Ct);
        Assert.Equal("Rii i25", (await renamed.Content.ReadFromJsonAsync<RemoteInfo>(Ct))!.Name);
        Assert.True(Volatile.Read(ref _remotesChanged) > 0);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/remotes/{remote.Id}", Ct)).StatusCode);
        Assert.Null(Assert.Single(await ListAsync()).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/remotes/{remote.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Tasten_anlernen_und_belegen()
    {
        var remote = (await (await _client.PostAsJsonAsync("/api/remotes", new RemoteAdoptRequest(Identity), Ct)).Content.ReadFromJsonAsync<RemoteInfo>(Ct))!;

        // Anlernen wartet auf den nächsten Druck; drücken, bis es angekommen ist
        var learn = _client.PostAsync($"/api/remotes/{remote.Id}/learn", null, Ct);
        for (var i = 0; i < 50 && !learn.IsCompleted; i++)
        {
            await _client.PostAsync("/api/remotes/simulated/KEY_C", null, Ct);
            await Task.Delay(100, Ct);
        }
        var learned = await (await learn).Content.ReadFromJsonAsync<RemoteLearnResponse>(Ct);
        Assert.Equal(new RemoteLearnResponse(true, "KEY_C"), learned);

        var put = await _client.PutAsJsonAsync($"/api/remotes/{remote.Id}/buttons",
            new[] { new RemoteButtonMapping("KEY_C", RemoteAction.AllOff, new RemoteAction(RemoteActionKind.Extra, Extra: "EPG")) }, Ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = Assert.Single((await put.Content.ReadFromJsonAsync<RemoteInfo>(Ct))!.Buttons);
        Assert.Equal(new RemoteButtonMapping("KEY_C", RemoteAction.AllOff, new RemoteAction(RemoteActionKind.Extra, Extra: "EPG")), saved);
        Assert.Single((await ListAsync()).Single(r => r.Id == remote.Id).Buttons);

        var bad = await _client.PutAsJsonAsync($"/api/remotes/{remote.Id}/buttons",
            new[] { new RemoteButtonMapping("KEY_X", new RemoteAction(RemoteActionKind.Scene, SceneId: 99)) }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Buttons[0].Press.SceneId", await bad.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/remotes/999/learn", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Ungueltige_Eingaben()
    {
        var unknown = await _client.PostAsJsonAsync("/api/remotes", new RemoteAdoptRequest("usb:dead:beef"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("Identity", await unknown.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync("/api/remotes/999", new RemoteUpdateRequest("x", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/api/remotes/simulated/KEY_GIBTSNICHT", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Standardbelegung()
    {
        var defaults = (await _client.GetFromJsonAsync<List<RemoteButtonDefault>>("/api/remotes/defaults", Ct))!;

        Assert.Contains(new RemoteButtonDefault("KEY_POWER", new RemoteAction(RemoteActionKind.AllOff), "Alles aus"), defaults);
        Assert.Contains(defaults, d => d.Button == "KEY_VOLUMEUP" && d.Action.Key == "VolumeUp" && d.Label == "Lauter");
    }

    [Fact]
    public async Task Ohne_Simulation_keine_Testfernbedienung()
    {
        await using var factory = new HubFactory();
        using var client = factory.CreateClient();

        Assert.Empty((await client.GetFromJsonAsync<List<RemoteInfo>>("/api/remotes", Ct))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/remotes/simulated/KEY_UP", null, Ct)).StatusCode);
    }
}
