using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteHub.Server.Updates;

/// <summary>Aktion nicht möglich; die Meldung geht an die Oberfläche.</summary>
public sealed class UpdateException(string message, int statusCode = StatusCodes.Status400BadRequest, Exception? inner = null)
    : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>Beschreibung im Paket, signiert. Erzeugt von <c>scripts/package.sh</c>.</summary>
/// <param name="Rid">Plattform, z. B. <c>linux-arm</c>.</param>
/// <param name="Sha256">Prüfsumme von <see cref="PackageEntry"/> (hex, klein).</param>
public sealed record UpdateManifest(string Format, string Version, string Rid, string Sha256, long Size, DateTimeOffset? Created)
{
    public const string FormatName = "remotehub-update";
    public const string ManifestEntry = "manifest.json";
    public const string SignatureEntry = "manifest.json.sig";
    public const string PackageEntry = "remotehub.tar.gz";
}

/// <summary>
/// Prüft ein Update-Paket: ein tar mit <c>manifest.json</c>, dessen Signatur (ECDSA P-256 mit SHA-256, DER, wie
/// <c>openssl dgst -sha256 -sign</c>) und <c>remotehub.tar.gz</c> in dieser Reihenfolge. Die Signatur deckt das
/// Manifest, das Manifest über die Prüfsumme das eigentliche Paket. <c>update.sh</c> prüft dasselbe noch einmal als root.
/// </summary>
public static class UpdatePackage
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static async Task<UpdateManifest> VerifyAsync(string file, string publicKeyPem, string rid, CancellationToken ct)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        try
        {
            await using var reader = new TarReader(stream);
            var manifestBytes = await ReadSmallEntryAsync(reader, UpdateManifest.ManifestEntry, 64 * 1024, ct);
            var signature = await ReadSmallEntryAsync(reader, UpdateManifest.SignatureEntry, 1024, ct);

            using (var ecdsa = ECDsa.Create())
            {
                ecdsa.ImportFromPem(publicKeyPem);
                bool valid;
                try
                {
                    valid = ecdsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
                }
                catch (CryptographicException)
                {
                    valid = false;
                }
                if (!valid)
                {
                    throw new UpdateException("Die Signatur des Pakets ist ungültig. Es stammt nicht aus den Releases des RemoteHub.");
                }
            }

            UpdateManifest? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, Web);
            }
            catch (JsonException)
            {
                manifest = null;
            }
            if (manifest is null || manifest.Format != UpdateManifest.FormatName || !AppVersion.IsValid(manifest.Version)
                || manifest.Sha256 is not { Length: 64 })
            {
                throw new UpdateException("Die Beschreibung im Paket ist unvollständig");
            }
            if (!string.Equals(manifest.Rid, rid, StringComparison.Ordinal))
            {
                throw new UpdateException($"Das Paket ist für {manifest.Rid}, der Hub läuft auf {rid}");
            }

            var entry = await reader.GetNextEntryAsync(copyData: false, ct);
            if (entry is null || Name(entry) != UpdateManifest.PackageEntry || !IsRegularFile(entry) || entry.DataStream is null)
            {
                throw new UpdateException($"{UpdateManifest.PackageEntry} fehlt im Paket");
            }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long size = 0;
            int read;
            while ((read = await entry.DataStream.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                size += read;
            }
            if (size != manifest.Size || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new UpdateException("Das Paket ist beschädigt (Prüfsumme stimmt nicht)");
            }
            return manifest;
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException)
        {
            throw new UpdateException("Die Datei ist kein Update-Paket des RemoteHub", inner: ex);
        }
    }

    private static async Task<byte[]> ReadSmallEntryAsync(TarReader reader, string name, int maxBytes, CancellationToken ct)
    {
        var entry = await reader.GetNextEntryAsync(copyData: false, ct);
        if (entry is null || Name(entry) != name || !IsRegularFile(entry) || entry.DataStream is null || entry.Length > maxBytes)
        {
            throw new UpdateException("Die Datei ist kein Update-Paket des RemoteHub");
        }
        using var memory = new MemoryStream();
        await entry.DataStream.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    /// <summary>tar schreibt je nach Aufruf „./name“.</summary>
    private static string Name(TarEntry entry) => entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;

    private static bool IsRegularFile(TarEntry entry) => entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
}
