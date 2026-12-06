using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Huherko.FakeSmtp.Tests.Server.Tls
{
    /// <summary>Certyfikaty testowe dla ADR-047 (wgrywanie PFX w panelu administratora).</summary>
    internal static class TlsTestCertificates
    {
        public const string ServerAuth = "1.3.6.1.5.5.7.3.1";
        public const string ClientAuth = "1.3.6.1.5.5.7.3.2";

        public static X509Certificate2 Rsa(string cn = "mail.example.test", string[] dnsNames = null, int keySize = 2048,
            DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null, string eku = ServerAuth)
        {
            using var rsa = RSA.Create(keySize);
            var request = new CertificateRequest("CN=" + cn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            AddExtensions(request, cn, dnsNames, eku);
            return request.CreateSelfSigned(notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddDays(365));
        }

        public static X509Certificate2 Ecdsa(string cn = "mail.example.test")
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + cn, ecdsa, HashAlgorithmName.SHA256);
            AddExtensions(request, cn, null, ServerAuth);
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
        }

        /// <summary>Certyfikat podpisany przez testowe CA: (CA bez klucza w PFX, liść z kluczem).</summary>
        public static (X509Certificate2 Ca, X509Certificate2 Leaf) Chain(string cn = "mail.example.test")
        {
            using var caKey = RSA.Create(2048);
            var caRequest = new CertificateRequest("CN=Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            X509Certificate2 ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(2));

            using var leafKey = RSA.Create(2048);
            var leafRequest = new CertificateRequest("CN=" + cn, leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            AddExtensions(leafRequest, cn, null, ServerAuth);
            byte[] serial = RandomNumberGenerator.GetBytes(12);
            using X509Certificate2 leafNoKey = leafRequest.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), serial);
            X509Certificate2 leaf = leafNoKey.CopyWithPrivateKey(leafKey);
            return (X509CertificateLoader.LoadCertificate(ca.RawData), leaf);
        }

        public static byte[] Pfx(X509Certificate2 cert, string password, params X509Certificate2[] extra)
        {
            var collection = new X509Certificate2Collection { cert };
            foreach (X509Certificate2 e in extra)
            {
                collection.Add(e);
            }

            return collection.Export(X509ContentType.Pkcs12, password);
        }

        private static void AddExtensions(CertificateRequest request, string cn, string[] dnsNames, string eku)
        {
            var san = new SubjectAlternativeNameBuilder();
            foreach (string name in dnsNames ?? new[] { cn })
            {
                san.AddDnsName(name);
            }

            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
            if (eku != null)
            {
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(eku) }, false));
            }
        }
    }
}
