using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteHub.Probe.AndroidTv;

/// <summary>
/// Client-Zertifikat für das Android-TV-Remote-Protokoll. Das Gerät merkt sich beim Pairing dieses
/// Zertifikat; geht es verloren, ist ein neues Pairing nötig. Aufbau wie in androidtvremote2
/// (RSA 2048, selbstsigniert, 10 Jahre gültig).
/// </summary>
internal static class AtvCertificate
{
    public const string FileName = "atv-client.pfx";

    public static bool Exists => File.Exists(FileName);

    public static X509Certificate2 LoadOrCreate()
    {
        if (!Exists)
        {
            using var key = RSA.Create(2048);
            var name = new X500DistinguishedName("CN=atvremote");
            var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, false));
            var alternativeNames = new SubjectAlternativeNameBuilder();
            alternativeNames.AddDnsName("atvremote");
            request.CertificateExtensions.Add(alternativeNames.Build());

            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
            File.WriteAllBytes(FileName, certificate.Export(X509ContentType.Pkcs12));
        }

        return X509CertificateLoader.LoadPkcs12FromFile(FileName, password: null);
    }
}
