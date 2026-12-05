using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Rnwood.Smtp4dev.Tests.Resources;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.Server.CertificateHelper
{
    public class CertificateHelperTests
    {
        [Fact]
        public void CanLoadCertificateAndKey()
        {
            var certificatePath = ResourceHelper.GetResourcePath("smtp4dev.crt");
            var certificateKeyPath = ResourceHelper.GetResourcePath("smtp4dev.key");

            var cert = Rnwood.Smtp4dev.Server.CertificateHelper.LoadCertificateWithKey(certificatePath, certificateKeyPath, "");

            cert.Should().NotBeNull();
            cert.HasPrivateKey.Should().BeTrue();
        }

        // Po przejściu z konstruktorów X509Certificate2 na X509CertificateLoader (SYSLIB0057) LoadCertificate
        // nadal ma przyjmować PFX z hasłem i bez oraz sam certyfikat PEM/DER.
        [Theory]
        [InlineData(null)]
        [InlineData("s3cret!")]
        public void LoadCertificate_Pfx_LoadsWithPrivateKey(string password)
        {
            using var source = CreateSelfSigned();
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, source.Export(X509ContentType.Pfx, password));

                using var cert = Rnwood.Smtp4dev.Server.CertificateHelper.LoadCertificate(path, password ?? "");

                cert.Thumbprint.Should().Be(source.Thumbprint);
                cert.HasPrivateKey.Should().BeTrue();
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void LoadCertificate_PemWithoutKey_LoadsCertificateOnly()
        {
            var certificatePath = ResourceHelper.GetResourcePath("smtp4dev.crt");

            using var cert = Rnwood.Smtp4dev.Server.CertificateHelper.LoadCertificate(certificatePath, "");

            cert.Should().NotBeNull();
            cert.HasPrivateKey.Should().BeFalse();
        }

        [Fact]
        public void CreateSelfSignedCertificate_HasExportablePrivateKey()
        {
            using var cert = Rnwood.Smtp4dev.Server.SSCertGenerator.CreateSelfSignedCertificate("localhost");

            cert.HasPrivateKey.Should().BeTrue();
            cert.Subject.Should().Be("CN=localhost");
            cert.Export(X509ContentType.Pkcs12).Should().NotBeEmpty();
        }

        private static X509Certificate2 CreateSelfSigned()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        }
    }
}