using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteHub.Drivers.AndroidTv;

/// <summary>
/// Client-Zertifikat für das Android-TV-Remote-Protokoll. Das Gerät merkt sich beim Pairing dieses
/// Zertifikat; geht es verloren, ist ein neues Pairing nötig. Aufbau wie in androidtvremote2
/// (RSA 2048, selbstsigniert, 10 Jahre gültig). Gespeichert wird es als PKCS#12 in Base64.
/// </summary>
internal static class AtvCertificate
{
    public static (X509Certificate2 Certificate, string Base64) Create()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(new X500DistinguishedName("CN=atvremote"), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, false));
        var alternativeNames = new SubjectAlternativeNameBuilder();
        alternativeNames.AddDnsName("atvremote");
        request.CertificateExtensions.Add(alternativeNames.Build());

        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var pfx = created.Export(X509ContentType.Pkcs12);
        return (X509CertificateLoader.LoadPkcs12(pfx, password: null), Convert.ToBase64String(pfx));
    }

    /// <summary>Liest das gespeicherte Zertifikat; null, wenn der Wert fehlt oder unbrauchbar ist.</summary>
    public static X509Certificate2? TryLoad(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }
        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(base64.Trim()), password: null);
            return certificate.HasPrivateKey ? certificate : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
