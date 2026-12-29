using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemoteHub.Server.Updates;

namespace RemoteHub.Server.Tests;

/// <summary>Baut Update-Pakete wie <c>scripts/package.sh</c>, mit einem eigenen Schlüssel.</summary>
public static class TestPackages
{
    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static string PublicPem(ECDsa key) => key.ExportSubjectPublicKeyInfoPem();

    /// <param name="payload">Inhalt von remotehub.tar.gz; ohne Angabe Zufallsdaten.</param>
    /// <param name="change">Ändert das Paket nach dem Signieren (Manifest, Signatur, Inhalt).</param>
    public static byte[] Build(ECDsa key, string version, string rid = "linux-arm", byte[]? payload = null,
        Func<(byte[] Manifest, byte[] Signature, byte[] Payload), (byte[] Manifest, byte[] Signature, byte[] Payload)>? change = null,
        bool payloadFirst = false)
    {
        payload ??= RandomNumberGenerator.GetBytes(5000);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = UpdateManifest.FormatName,
            version,
            rid,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(payload)),
            size = payload.Length,
            created = DateTimeOffset.UtcNow,
        });
        var signature = key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var parts = change?.Invoke((manifest, signature, payload)) ?? (manifest, signature, payload);

        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Gnu, leaveOpen: true))
        {
            if (payloadFirst)
            {
                Add(writer, UpdateManifest.PackageEntry, parts.Payload);
            }
            Add(writer, UpdateManifest.ManifestEntry, parts.Manifest);
            Add(writer, UpdateManifest.SignatureEntry, parts.Signature);
            if (!payloadFirst)
            {
                Add(writer, UpdateManifest.PackageEntry, parts.Payload);
            }
        }
        return stream.ToArray();
    }

    private static void Add(TarWriter writer, string name, byte[] data) =>
        writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
}

public sealed class UpdatePackageTests : IDisposable
{
    private readonly ECDsa _key = TestPackages.NewKey();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"remotehub-paket-{Guid.NewGuid():N}.tar");
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _key.Dispose();
        File.Delete(_file);
    }

    private async Task<UpdateManifest> VerifyAsync(byte[] package, string? publicKey = null)
    {
        await File.WriteAllBytesAsync(_file, package, Ct);
        return await UpdatePackage.VerifyAsync(_file, publicKey ?? TestPackages.PublicPem(_key), "linux-arm", Ct);
    }

    [Fact]
    public async Task Gueltiges_Paket()
    {
        var manifest = await VerifyAsync(TestPackages.Build(_key, "0.2.0"));

        Assert.Equal(("0.2.0", "linux-arm"), (manifest.Version, manifest.Rid));
    }

    [Fact]
    public async Task Fremder_Schluessel_wird_abgelehnt()
    {
        using var other = TestPackages.NewKey();
        var ex = await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(TestPackages.Build(other, "0.2.0")));
        Assert.Contains("Signatur", ex.Message);
    }

    [Fact]
    public async Task Geaenderter_Inhalt_wird_abgelehnt()
    {
        var package = TestPackages.Build(_key, "0.2.0", change: p => (p.Manifest, p.Signature, [.. p.Payload.Take(4999), 0x42]));
        var ex = await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(package));
        Assert.Contains("Prüfsumme", ex.Message);
    }

    [Fact]
    public async Task Geaendertes_Manifest_wird_abgelehnt()
    {
        var package = TestPackages.Build(_key, "0.2.0",
            change: p => (Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(p.Manifest).Replace("0.2.0", "9.9.9")), p.Signature, p.Payload));
        var ex = await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(package));
        Assert.Contains("Signatur", ex.Message);
    }

    [Fact]
    public async Task Falsche_Plattform_wird_abgelehnt()
    {
        var ex = await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(TestPackages.Build(_key, "0.2.0", rid: "linux-x64")));
        Assert.Contains("linux-x64", ex.Message);
    }

    [Fact]
    public async Task Falsche_Reihenfolge_wird_abgelehnt()
    {
        await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(TestPackages.Build(_key, "0.2.0", payloadFirst: true)));
    }

    [Fact]
    public async Task Andere_Datei_wird_abgelehnt()
    {
        var ex = await Assert.ThrowsAsync<UpdateException>(() => VerifyAsync(RandomNumberGenerator.GetBytes(3000)));
        Assert.Contains("kein Update-Paket", ex.Message);
    }

    [Theory]
    [InlineData("0.2.0", "0.1.9", 1)]
    [InlineData("0.10.0", "0.9.0", 1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.10", -1)]
    [InlineData("v0.2.0", "0.2.0+abc", 0)]
    [InlineData("0.0.1-6e81e36-geaendert", "0.0.1", -1)]
    public void Versionen_vergleichen(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppVersion.Compare(a, b)));
        Assert.Equal(-expected, Math.Sign(AppVersion.Compare(b, a)));
    }

    [Theory]
    [InlineData("0.2.0", true)]
    [InlineData("0.2.0-rc.1+abc", true)]
    [InlineData("../../etc", false)]
    [InlineData("0.2.0 x", false)]
    [InlineData("", false)]
    public void Versionen_als_Verzeichnisname(string version, bool valid) => Assert.Equal(valid, AppVersion.IsValid(version));
}
