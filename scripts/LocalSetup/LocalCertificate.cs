using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class LocalCertificate
{
    public const int LifetimeDays = 30;

    public static X509Certificate2? Find()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store.Certificates.Cast<X509Certificate2>()
            .Where(c => c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(7)
                && c.GetKeyAlgorithm() == "1.2.840.113549.1.1.1"
                && c.MatchesHostname("localhost", allowWildcards: false, allowCommonName: false)
                && c.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                    .Any(ext => ext.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1")))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault(c => c.Verify());
    }

    public static X509Certificate2 Create(string siteName, Stack<Action> rollback)
    {
        // HTTP.sys needs a persistent machine key. Only the public certificate is trusted by this user.
        using var key = CngKey.Create(CngAlgorithm.Rsa, $"{siteName}-{Guid.NewGuid():N}", new()
        {
            KeyCreationOptions = CngKeyCreationOptions.MachineKey,
            Parameters = { new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None) }
        });
        string keyName = key.KeyName!;
        rollback.Push(() =>
        {
            using var saved = CngKey.Open(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey);
            saved.Delete();
        });
        using var rsa = new RSACng(key);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(LifetimeDays));
        cert.FriendlyName = $"{siteName} localhost (temporary)";
        Add(cert, StoreName.My, StoreLocation.LocalMachine, rollback);
        using var publicOnly = X509CertificateLoader.LoadCertificate(cert.RawData);
        Add(publicOnly, StoreName.Root, StoreLocation.CurrentUser, rollback);
        return cert;
    }

    private static void Add(X509Certificate2 cert, StoreName name, StoreLocation location, Stack<Action> rollback)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadWrite);
        store.Add(cert);
        byte[] raw = cert.RawData;
        rollback.Push(() =>
        {
            using var target = new X509Store(name, location);
            target.Open(OpenFlags.ReadWrite);
            using var copy = X509CertificateLoader.LoadCertificate(raw);
            target.Remove(copy);
        });
    }
}
