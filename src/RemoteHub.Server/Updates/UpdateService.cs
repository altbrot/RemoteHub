using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core;

namespace RemoteHub.Server.Updates;

/// <summary>
/// Aktualisieren aus der Oberfläche. Der Hub sucht nur auf Knopfdruck (GitHub Releases), lädt das Paket nach
/// <c>/var/lib/remotehub/updates</c> oder nimmt ein hochgeladenes an und prüft es. Installieren darf er selbst nicht
/// (eigener Benutzer, <c>NoNewPrivileges</c>): Er legt <see cref="UpdateOptions.RequestFile"/> an, die Path-Unit
/// <c>remotehub-update.path</c> startet <c>update.sh</c> der laufenden Version als root. Das prüft das Paket erneut,
/// sichert die Datenbank, installiert und rollt zurück, wenn die neue Version nicht antwortet.
/// </summary>
public sealed class UpdateService(
    IOptions<UpdateOptions> options,
    IOptions<RemoteHubOptions> hubOptions,
    IHttpClientFactory httpFactory,
    IHostApplicationLifetime lifetime,
    ILogger<UpdateService> logger)
{
    public const string HttpClientName = "updates";
    private const string AssetSuffix = ".tar";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<string> EmbeddedKey = new(() =>
    {
        using var stream = typeof(UpdateService).Assembly.GetManifestResourceStream("update-key.pem")
            ?? throw new InvalidOperationException("Öffentlicher Schlüssel für Updates fehlt im Programm");
        return new StreamReader(stream).ReadToEnd();
    });

    private readonly Lock _lock = new();
    private UpdatePhase _phase = UpdatePhase.Idle;
    private UpdateRelease? _latest;
    private string? _latestUrl;
    private long? _done;
    private long? _total;
    private string? _readyVersion;
    private string? _error;
    private CancellationTokenSource? _downloadCts;

    private UpdateOptions Options => options.Value;

    private string PackageDir => Path.Combine(hubOptions.Value.ResolvedDataPath, "updates");

    /// <summary>Fester Name; <c>update.sh</c> erwartet das geprüfte Paket genau hier.</summary>
    private string PackageFile => Path.Combine(PackageDir, "update.tar");

    private string Rid => string.IsNullOrEmpty(Options.RuntimeIdentifier) ? RuntimeInformation.RuntimeIdentifier : Options.RuntimeIdentifier;

    private string PublicKey => string.IsNullOrEmpty(Options.PublicKey) ? EmbeddedKey.Value : Options.PublicKey;

    private string UpdateScript => string.IsNullOrEmpty(Options.UpdateScript)
        ? Path.Combine(AppContext.BaseDirectory, "scripts", "update.sh")
        : Options.UpdateScript;

    public UpdateStatus GetStatus()
    {
        var result = ReadResult();
        lock (_lock)
        {
            return new UpdateStatus(
                AppVersion.Current,
                AppVersion.Display,
                _phase,
                _latest,
                _latest is not null && _latestUrl is not null && AppVersion.Compare(_latest.Version, AppVersion.Current) > 0,
                _done,
                _total,
                _readyVersion,
                _error,
                result,
                CannotInstallReason());
        }
    }

    /// <summary>Fragt GitHub nach der neuesten Version (ohne Vorabversionen).</summary>
    public async Task<UpdateStatus> CheckAsync(CancellationToken ct)
    {
        var repository = Options.Repository?.Trim();
        if (string.IsNullOrEmpty(repository))
        {
            throw new UpdateException("Kein Repository eingestellt (RemoteHub:Update:Repository)");
        }
        Begin(UpdatePhase.Checking, keepPackage: true);
        try
        {
            using var client = httpFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Options.ApiBaseUrl.TrimEnd('/')}/repos/{repository}/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new UpdateException($"Für {repository} ist noch keine Version veröffentlicht", StatusCodes.Status404NotFound);
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"GitHub antwortet mit {(int)response.StatusCode} {response.ReasonPhrase}", StatusCodes.Status502BadGateway);
            }
            var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(Web, ct)
                ?? throw new UpdateException("Leere Antwort von GitHub", StatusCodes.Status502BadGateway);
            var version = release.TagName?.TrimStart('v', 'V') ?? "";
            if (!AppVersion.IsValid(version))
            {
                throw new UpdateException($"Unbekannte Versionsangabe „{release.TagName}“", StatusCodes.Status502BadGateway);
            }
            var asset = release.Assets?.FirstOrDefault(a => a.Name == $"remotehub-{version}-{Rid}{AssetSuffix}");
            var newer = AppVersion.Compare(version, AppVersion.Current) > 0;
            lock (_lock)
            {
                _latest = new UpdateRelease(version, string.IsNullOrWhiteSpace(release.Name) ? release.TagName! : release.Name,
                    release.Body, release.PublishedAt, release.HtmlUrl, asset?.Size);
                _latestUrl = asset?.BrowserDownloadUrl;
            }
            if (newer && asset is null)
            {
                throw new UpdateException($"Version {version} enthält kein Paket für {Rid}", StatusCodes.Status404NotFound);
            }
            logger.LogInformation("Update-Suche: neueste Version {Version}, installiert {Current}", version, AppVersion.Current);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"GitHub nicht erreichbar: {ex.Message}", StatusCodes.Status502BadGateway, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("GitHub antwortet nicht", StatusCodes.Status504GatewayTimeout, ex);
        }
        finally
        {
            End();
        }
        return GetStatus();
    }

    /// <summary>Lädt die gefundene neuere Version im Hintergrund und prüft sie. Fortschritt über <see cref="GetStatus"/>.</summary>
    public UpdateStatus StartDownload()
    {
        string url;
        string version;
        CancellationToken token;
        lock (_lock)
        {
            if (_latest is null || _latestUrl is null || AppVersion.Compare(_latest.Version, AppVersion.Current) <= 0)
            {
                throw new UpdateException("Keine neuere Version gefunden. Zuerst nach Updates suchen.", StatusCodes.Status409Conflict);
            }
            ThrowIfBusy();
            url = _latestUrl;
            version = _latest.Version;
            _phase = UpdatePhase.Downloading;
            _error = null;
            _readyVersion = null;
            _done = 0;
            _total = _latest.Size;
            _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            token = _downloadCts.Token;
        }
        _ = Task.Run(() => DownloadAsync(url, version, token), CancellationToken.None);
        return GetStatus();
    }

    private async Task DownloadAsync(string url, string version, CancellationToken ct)
    {
        var temp = Path.Combine(PackageDir, "download.tmp");
        try
        {
            Directory.CreateDirectory(PackageDir);
            File.Delete(PackageFile);
            using var client = httpFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            lock (_lock)
            {
                _total = response.Content.Headers.ContentLength ?? _total;
            }
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            {
                await SaveAsync(source, temp, done => { lock (_lock) { _done = done; } }, ct);
            }

            lock (_lock)
            {
                _phase = UpdatePhase.Verifying;
            }
            var manifest = await VerifyAsync(temp, ct);
            if (manifest.Version != version)
            {
                throw new UpdateException($"Das Paket enthält Version {manifest.Version} statt {version}");
            }
            File.Move(temp, PackageFile, overwrite: true);
            lock (_lock)
            {
                _readyVersion = manifest.Version;
            }
            logger.LogInformation("Update {Version} heruntergeladen und geprüft", manifest.Version);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Download des Updates abgebrochen");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Download des Updates fehlgeschlagen");
            lock (_lock)
            {
                _error = ex is UpdateException ? ex.Message : $"Download fehlgeschlagen: {ex.Message}";
            }
        }
        finally
        {
            TryDelete(temp);
            End();
        }
    }

    /// <summary>Nimmt ein Paket von Hand entgegen (ohne Internet, z. B. aus den GitHub Releases heruntergeladen).</summary>
    public async Task<UpdateStatus> UploadAsync(Stream body, CancellationToken ct)
    {
        Begin(UpdatePhase.Verifying, keepPackage: false);
        var temp = Path.Combine(PackageDir, "upload.tmp");
        try
        {
            Directory.CreateDirectory(PackageDir);
            File.Delete(PackageFile);
            await SaveAsync(body, temp, _ => { }, ct);
            var manifest = await VerifyAsync(temp, ct);
            File.Move(temp, PackageFile, overwrite: true);
            lock (_lock)
            {
                _readyVersion = manifest.Version;
            }
            logger.LogInformation("Update {Version} hochgeladen und geprüft", manifest.Version);
        }
        finally
        {
            TryDelete(temp);
            End();
        }
        return GetStatus();
    }

    /// <summary>Geprüftes Paket verwerfen bzw. laufenden Download abbrechen.</summary>
    public UpdateStatus Discard()
    {
        lock (_lock)
        {
            if (_phase == UpdatePhase.Installing)
            {
                throw new UpdateException("Die Installation läuft schon", StatusCodes.Status409Conflict);
            }
            _downloadCts?.Cancel();
            _readyVersion = null;
            _error = null;
            if (_phase == UpdatePhase.Ready)
            {
                _phase = UpdatePhase.Idle;
            }
        }
        TryDelete(PackageFile);
        return GetStatus();
    }

    /// <summary>Fordert die Installation an. Danach stoppt <c>update.sh</c> den Hub und startet die neue Version.</summary>
    public UpdateStatus RequestInstall()
    {
        lock (_lock)
        {
            if (_phase != UpdatePhase.Ready || _readyVersion is null || !File.Exists(PackageFile))
            {
                throw new UpdateException(_phase == UpdatePhase.Installing ? "Die Installation läuft schon" : "Kein geprüftes Paket vorhanden",
                    StatusCodes.Status409Conflict);
            }
            if (CannotInstallReason() is { } reason)
            {
                throw new UpdateException(reason);
            }
            try
            {
                File.WriteAllText(Options.RequestFile, _readyVersion);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdateException($"Installation lässt sich nicht anfordern: {ex.Message}", StatusCodes.Status500InternalServerError, ex);
            }
            _phase = UpdatePhase.Installing;
            logger.LogWarning("Update auf {Version} angefordert ({Request}), der Hub startet gleich neu", _readyVersion, Options.RequestFile);
        }
        return GetStatus();
    }

    private async Task<UpdateManifest> VerifyAsync(string file, CancellationToken ct)
    {
        var manifest = await UpdatePackage.VerifyAsync(file, PublicKey, Rid, ct);
        if (AppVersion.Compare(manifest.Version, AppVersion.Current) <= 0)
        {
            throw new UpdateException($"Version {manifest.Version} ist nicht neuer als die installierte ({AppVersion.Current})");
        }
        return manifest;
    }

    private async Task SaveAsync(Stream source, string file, Action<long> progress, CancellationToken ct)
    {
        await using var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            done += read;
            if (done > Options.MaxPackageBytes)
            {
                throw new UpdateException($"Die Datei ist größer als {Options.MaxPackageBytes / 1024 / 1024} MB");
            }
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            progress(done);
        }
        await target.FlushAsync(ct);
        // Atomar und dauerhaft: das Dateisystem schreibt sonst bis zu 10 Minuten später (commit=600)
        target.Flush(flushToDisk: true);
    }

    private void Begin(UpdatePhase phase, bool keepPackage)
    {
        lock (_lock)
        {
            ThrowIfBusy();
            _phase = phase;
            _error = null;
            if (!keepPackage)
            {
                _readyVersion = null;
            }
        }
    }

    private void End()
    {
        lock (_lock)
        {
            if (_phase != UpdatePhase.Installing)
            {
                _phase = _readyVersion is null ? UpdatePhase.Idle : UpdatePhase.Ready;
            }
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void ThrowIfBusy()
    {
        var busy = _phase switch
        {
            UpdatePhase.Checking => "Die Suche läuft noch",
            UpdatePhase.Downloading => "Der Download läuft noch",
            UpdatePhase.Verifying => "Das Paket wird gerade geprüft",
            UpdatePhase.Installing => "Die Installation läuft schon",
            _ => null,
        };
        if (busy is not null)
        {
            throw new UpdateException(busy, StatusCodes.Status409Conflict);
        }
    }

    /// <summary>Installieren geht nur im Dienst, der mit <c>install.sh</c> eingerichtet ist.</summary>
    private string? CannotInstallReason()
    {
        if (!OperatingSystem.IsLinux())
        {
            return "Installieren geht nur auf dem Pi";
        }
        if (!File.Exists(UpdateScript))
        {
            return "Diese Version wurde ohne Update-Skript installiert. Einmal mit scripts/deploy.sh und install.sh installieren.";
        }
        if (!File.Exists(Options.PathUnit))
        {
            return "Die Unit remotehub-update.path fehlt. Einmal mit install.sh installieren.";
        }
        if (Path.GetDirectoryName(Options.RequestFile) is { } directory && !Directory.Exists(directory))
        {
            return $"{directory} fehlt; läuft der Hub als Dienst?";
        }
        return null;
    }

    private UpdateResult? ReadResult()
    {
        try
        {
            return File.Exists(Options.ResultFile)
                ? JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(Options.ResultFile), Web)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("{File} lässt sich nicht löschen: {Message}", file, ex.Message);
        }
    }

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("assets")] List<GitHubAsset>? Assets);

    private sealed record GitHubAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? BrowserDownloadUrl,
        [property: JsonPropertyName("size")] long? Size);
}
