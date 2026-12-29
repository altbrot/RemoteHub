using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

public sealed class LiveTests : IAsyncLifetime
{
    private readonly HubFactory _factory = new();
    private HttpClient _client = null!;
    private HubConnection _hub = null!;
    private readonly Channel<DeviceInfo> _changed = Channel.CreateUnbounded<DeviceInfo>();
    private readonly Channel<int> _removed = Channel.CreateUnbounded<int>();
    private readonly Channel<SceneStatus> _sceneStatus = Channel.CreateUnbounded<SceneStatus>();
    private int _scenesChanged;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _client = _factory.CreateClient();
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, LiveHubMethods.Path.TrimStart('/')), options =>
            {
                // Der Testserver kann keine WebSockets über den HttpClient
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            })
            .Build();
        _hub.On<DeviceInfo>(LiveHubMethods.DeviceChanged, d => _changed.Writer.TryWrite(d));
        _hub.On<int>(LiveHubMethods.DeviceRemoved, id => _removed.Writer.TryWrite(id));
        _hub.On<SceneStatus>(LiveHubMethods.SceneStatus, s => _sceneStatus.Writer.TryWrite(s));
        _hub.On(LiveHubMethods.ScenesChanged, () => Interlocked.Increment(ref _scenesChanged));
        await _hub.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<DeviceInfo> NextChangeAsync(Func<DeviceInfo, bool> match)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var device = await _changed.Reader.ReadAsync(timeout.Token);
            if (match(device))
            {
                return device;
            }
        }
    }

    [Fact]
    public async Task Szenen_und_Fortschritt_kommen_live_an()
    {
        var device = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);
        var scene = await (await _client.PostAsJsonAsync("/api/scenes", new SceneRequest("Fernsehen", [new SceneDevice(device!.Id, "HDMI1")]), Ct))
            .Content.ReadFromJsonAsync<SceneInfo>(Ct);

        await _client.PostAsync($"/api/scenes/{scene!.Id}/start", null, Ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        SceneStatus status;
        do
        {
            status = await _sceneStatus.Reader.ReadAsync(timeout.Token);
        }
        while (status.Running);
        Assert.Equal(scene.Id, status.ActiveSceneId);
        Assert.All(status.Tasks, t => Assert.Equal(SceneTaskState.Done, t.State));
        Assert.True(Volatile.Read(ref _scenesChanged) > 0, "ScenesChanged nach dem Anlegen fehlt");
    }

    [Fact]
    public async Task Aenderungen_kommen_live_an()
    {
        var created = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);
        Assert.Equal("TV", (await NextChangeAsync(d => d.Id == created!.Id)).Name);

        await _client.PostAsJsonAsync($"/api/devices/{created!.Id}/power", new PowerRequest(true), Ct);
        await NextChangeAsync(d => d.Id == created.Id && d.State.Power == PowerState.On);

        await _client.DeleteAsync($"/api/devices/{created.Id}", Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Assert.Equal(created.Id, await _removed.Reader.ReadAsync(timeout.Token));
    }
}
