using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Contracts;
using RemoteHub.Server.Updates;

namespace RemoteHub.Server.Tests;

/// <summary>Update über die API: suchen (GitHub nachgebildet), herunterladen, hochladen, Installation anfordern.</summary>
public sealed class UpdateApiTests : IAsyncLifetime
{
    private const string Repository = "test/remotehub";
    private readonly ECDsa _key = TestPackages.NewKey();
    private readonly FakeGitHub _github = new();
    private readonly string _system = Path.Combine(Path.GetTempPath(), "remotehub-tests", $"system-{Guid.NewGuid():N}");
    private HubFactory _factory = null!;
    private HttpClient _client = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private string RequestFile => Path.Combine(_system, "run", "update");

    private string ResultFile => Path.Combine(_system, "result.json");

    public ValueTask InitializeAsync()
    {
        // Wie auf dem Pi nach install.sh: Update-Skript, Path-Unit und RuntimeDirectory vorhanden
        Directory.CreateDirectory(Path.Combine(_system, "run"));
        File.WriteAllText(Path.Combine(_system, "update.sh"), "");
        File.WriteAllText(Path.Combine(_system, "remotehub-update.path"), "");

        _factory = new HubFactory(configure: builder =>
        {
            builder.UseSetting("RemoteHub:Update:Repository", Repository);
            builder.UseSetting("RemoteHub:Update:PublicKey", TestPackages.PublicPem(_key));
            builder.UseSetting("RemoteHub:Update:RuntimeIdentifier", "linux-arm");
            builder.UseSetting("RemoteHub:Update:UpdateScript", Path.Combine(_system, "update.sh"));
            builder.UseSetting("RemoteHub:Update:PathUnit", Path.Combine(_system, "remotehub-update.path"));
            builder.UseSetting("RemoteHub:Update:RequestFile", RequestFile);
            builder.UseSetting("RemoteHub:Update:ResultFile", ResultFile);
            builder.ConfigureTestServices(services =>
                services.AddHttpClient(UpdateService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _github));
        });
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        _key.Dispose();
        Directory.Delete(_system, recursive: true);
    }

    private async Task<UpdateStatus> StatusAsync() => (await _client.GetFromJsonAsync<UpdateStatus>("/api/update", Ct))!;

    private async Task<UpdateStatus> PostAsync(string path)
    {
        using var response = await _client.PostAsync(path, null, Ct);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<UpdateStatus>(Ct))!;
    }

    private async Task<UpdateStatus> WaitWhileAsync(params UpdatePhase[] phases)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var status = await StatusAsync();
            if (!phases.Contains(status.Phase))
            {
                return status;
            }
            Assert.True(watch.ElapsedMilliseconds < 10_000, $"hängt in {status.Phase}");
            await Task.Delay(20, Ct);
        }
    }

    private async Task<HttpResponseMessage> UploadAsync(byte[] package)
    {
        var content = new ByteArrayContent(package);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await _client.PostAsync("/api/update/upload", content, Ct);
    }

    [Fact]
    public async Task Suchen_herunterladen_und_installieren()
    {
        _github.Publish("90.2.0", TestPackages.Build(_key, "90.2.0"), notes: "Neu: Einstellungen sichern");

        var found = await PostAsync("/api/update/check");
        Assert.True(found.UpdateAvailable);
        Assert.Equal(("90.2.0", "Neu: Einstellungen sichern"), (found.Latest!.Version, found.Latest.Notes));
        Assert.Null(found.CannotInstall);

        Assert.Equal(UpdatePhase.Downloading, (await PostAsync("/api/update/download")).Phase);
        var ready = await WaitWhileAsync(UpdatePhase.Downloading, UpdatePhase.Verifying);
        Assert.Null(ready.Error);
        Assert.Equal((UpdatePhase.Ready, "90.2.0"), (ready.Phase, ready.ReadyVersion));
        Assert.True(File.Exists(Path.Combine(_factory.DataPath, "updates", "update.tar")));

        var installing = await PostAsync("/api/update/install");
        Assert.Equal(UpdatePhase.Installing, installing.Phase);
        Assert.Equal("90.2.0", await File.ReadAllTextAsync(RequestFile, Ct));
    }

    [Fact]
    public async Task Aktuelle_Version_bietet_nichts_an()
    {
        _github.Publish(AppVersion.Current, TestPackages.Build(_key, AppVersion.Current));

        var status = await PostAsync("/api/update/check");

        Assert.False(status.UpdateAvailable);
        using var download = await _client.PostAsync("/api/update/download", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, download.StatusCode);
    }

    [Fact]
    public async Task Noch_nichts_veroeffentlicht()
    {
        using var response = await _client.PostAsync("/api/update/check", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("noch keine Version", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Manipuliertes_Paket_beim_Download_wird_verworfen()
    {
        using var other = TestPackages.NewKey();
        _github.Publish("90.2.0", TestPackages.Build(other, "90.2.0"));
        await PostAsync("/api/update/check");

        await PostAsync("/api/update/download");
        var status = await WaitWhileAsync(UpdatePhase.Downloading, UpdatePhase.Verifying);

        Assert.Equal(UpdatePhase.Idle, status.Phase);
        Assert.Contains("Signatur", status.Error);
        Assert.False(File.Exists(Path.Combine(_factory.DataPath, "updates", "update.tar")));
    }

    [Fact]
    public async Task Paket_hochladen_und_verwerfen()
    {
        using var response = await UploadAsync(TestPackages.Build(_key, "90.3.0"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ready = (await response.Content.ReadFromJsonAsync<UpdateStatus>(Ct))!;
        Assert.Equal((UpdatePhase.Ready, "90.3.0"), (ready.Phase, ready.ReadyVersion));

        using var discard = await _client.DeleteAsync("/api/update/package", Ct);
        var status = (await discard.Content.ReadFromJsonAsync<UpdateStatus>(Ct))!;
        Assert.Equal(UpdatePhase.Idle, status.Phase);
        Assert.Null(status.ReadyVersion);
        using var install = await _client.PostAsync("/api/update/install", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, install.StatusCode);
        Assert.False(File.Exists(RequestFile));
    }

    [Fact]
    public async Task Aeltere_Version_wird_beim_Hochladen_abgelehnt()
    {
        using var response = await UploadAsync(TestPackages.Build(_key, "0.0.1-alt"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("nicht neuer", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(UpdatePhase.Idle, (await StatusAsync()).Phase);
    }

    [Fact]
    public async Task Ergebnis_des_Update_Skripts_wird_angezeigt()
    {
        await File.WriteAllTextAsync(ResultFile,
            """{"status":"rolled-back","version":"90.2.0","message":"Version 0.2.0 ist nicht gestartet","time":"2026-12-29T10:00:00+01:00"}""", Ct);

        var result = (await StatusAsync()).LastResult;

        Assert.Equal((UpdateResult.RolledBack, "90.2.0"), (result!.Status, result.Version));
    }

    /// <summary>Antwortet wie die GitHub-API (<c>releases/latest</c>) und liefert das Paket aus.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private string? _version;
        private byte[]? _package;
        private string? _notes;

        public void Publish(string version, byte[] package, string? notes = null) => (_version, _package, _notes) = (version, package, notes);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Contains("RemoteHub", request.Headers.UserAgent.ToString());
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/repos/{Repository}/releases/latest" && _version is not null)
            {
                var json = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["tag_name"] = $"v{_version}",
                    ["name"] = $"RemoteHub {_version}",
                    ["body"] = _notes,
                    ["published_at"] = "2026-12-29T10:00:00Z",
                    ["html_url"] = $"https://github.com/{Repository}/releases/tag/v{_version}",
                    ["assets"] = new[]
                    {
                        new Dictionary<string, object>
                        {
                            ["name"] = $"remotehub-{_version}-linux-arm.tar",
                            ["browser_download_url"] = $"https://github.com/{Repository}/releases/download/v{_version}/paket.tar",
                            ["size"] = _package!.Length,
                        },
                    },
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
            if (path.EndsWith("/paket.tar", StringComparison.Ordinal) && _package is not null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_package) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
