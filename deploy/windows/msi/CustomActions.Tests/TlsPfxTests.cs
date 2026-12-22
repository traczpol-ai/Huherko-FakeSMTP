using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Huherko.FakeSmtp.MsiActions.Tests
{
    /// <summary>Certyfikat TLS z pliku PFX: właściwości TLS_PFX_FILE / TLS_PFX_PASSWORD / TLS_MODE i sprawdzenie pliku.</summary>
    public sealed class TlsPfxTests : IDisposable
    {
        private const string PfxPassword = "Pfx-Haslo-Testowe-9";
        private const string AdminPassword = "Mocne-Haslo-2026!";
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-pfx-" + Guid.NewGuid().ToString("N"));

        public TlsPfxTests() => Directory.CreateDirectory(dir);

        public void Dispose() => Directory.Delete(dir, true);

        [Fact]
        public void PfxFile_AddsScriptParameters_PasswordOnlyOnStdinAfterAdminPassword()
        {
            var c = InstallerConfigTests.Parse(new()
            {
                ["ADMIN_USER"] = "admin",
                ["ADMIN_PASSWORD"] = AdminPassword,
                ["TLS_PFX_FILE"] = @"C:\Certyfikaty\serwer firmy.pfx",
                ["TLS_PFX_PASSWORD"] = PfxPassword,
                ["TLS_MODE"] = "implicittls",
            }, out var errors);
            Assert.Empty(errors);

            string cmd = c.BuildInstallCommand();
            Assert.Contains(@" -TlsCertificatePath 'C:\Certyfikaty\serwer firmy.pfx' -TlsCertificatePasswordFromStdin", cmd);
            Assert.Contains(" -TlsMode 'ImplicitTls'", cmd);
            Assert.DoesNotContain(PfxPassword, cmd);
            Assert.DoesNotContain(PfxPassword, InstallerConfig.BuildPwshArguments(cmd));

            Assert.Equal(AdminPassword + "\n" + PfxPassword, c.BuildStandardInput());
            string described = c.Describe(true);
            Assert.DoesNotContain(PfxPassword, described);
            Assert.Contains("TLS_PFX_PASSWORD=(given, hidden)", described);
        }

        [Fact]
        public void PfxWithoutAdmin_StdinHasOnlyPfxPassword_EmptyPasswordIsAnEmptyLine()
        {
            var c = InstallerConfigTests.Parse(new() { ["TLS_PFX_FILE"] = @"C:\c\s.pfx", ["TLS_PFX_PASSWORD"] = PfxPassword }, out var errors);
            Assert.Empty(errors);
            Assert.Equal(PfxPassword, c.BuildStandardInput());

            c = InstallerConfigTests.Parse(new() { ["TLS_PFX_FILE"] = @"C:\c\s.pfx" }, out errors);
            Assert.Empty(errors);
            Assert.Equal(string.Empty, c.BuildStandardInput());
            Assert.DoesNotContain("-TlsMode", c.BuildInstallCommand());
        }

        [Fact]
        public void NoTlsProperties_NoTlsParametersAndNoStdin()
        {
            var c = InstallerConfigTests.Parse(new(), out var errors);
            Assert.Empty(errors);
            Assert.Null(c.BuildStandardInput());
            Assert.DoesNotContain("-Tls", c.BuildInstallCommand());
        }

        [Theory]
        [InlineData("TLS_PFX_FILE", "serwer.pfx", "TLS_PFX_FILE must be the full path")]
        [InlineData("TLS_PFX_FILE", "C:\\c\\\"x.pfx", "TLS_PFX_FILE contains characters that are not allowed")]
        [InlineData("TLS_MODE", "Ssl", "TLS_MODE must be")]
        [InlineData("TLS_PFX_PASSWORD", "samo-haslo", "TLS_PFX_PASSWORD was given without TLS_PFX_FILE")]
        public void InvalidTlsProperties_AreRejected(string name, string value, string expected)
        {
            InstallerConfigTests.Parse(new() { [name] = value }, out var errors);
            var e = Assert.Single(errors);
            Assert.Equal(InstallerErrors.InvalidProperty, e.Code);
            Assert.StartsWith(expected, e.Detail);
            Assert.DoesNotContain("samo-haslo", e.Detail);
        }

        [Fact]
        public void PfxPasswordWithNewLine_IsRejected()
        {
            InstallerConfigTests.Parse(new() { ["TLS_PFX_FILE"] = @"C:\c\s.pfx", ["TLS_PFX_PASSWORD"] = "a\nb" }, out var errors);
            Assert.Contains(errors, e => e.Detail.Contains("new line"));
        }

        [Fact]
        public void Check_ValidRsaCertificate_ReturnsThumbprint()
        {
            var (path, thumbprint) = CreatePfx("ok.pfx");
            var errors = PfxCertificateCheck.Validate(path, PfxPassword, DateTime.UtcNow, out var info);
            Assert.Empty(errors);
            Assert.Equal(thumbprint, info.Thumbprint);
            Assert.Equal("CN=mail.example.test", info.Subject);
            Assert.False(info.ExpiresSoon);
        }

        [Fact]
        public void Check_NoEkuAndEcdsa_AreAccepted()
        {
            Assert.Empty(PfxCertificateCheck.Validate(CreatePfx("noeku.pfx", eku: Array.Empty<string>()).Path, PfxPassword, DateTime.UtcNow, out _));
            Assert.Empty(PfxCertificateCheck.Validate(CreatePfx("ec.pfx", ecdsa: true).Path, PfxPassword, DateTime.UtcNow, out _));
        }

        [Fact]
        public void Check_WrongPassword_ClearMessageWithoutPasswords()
        {
            var (path, _) = CreatePfx("bad.pfx");
            var e = Assert.Single(PfxCertificateCheck.Validate(path, "Zle-Haslo-1", DateTime.UtcNow, out var info));
            Assert.Null(info);
            Assert.Equal(InstallerErrors.InvalidTlsCertificate, e.Code);
            Assert.Contains("wrong password", e.Detail);
            Assert.DoesNotContain("Zle-Haslo-1", e.ToString());
            Assert.DoesNotContain(PfxPassword, e.ToString());
            Assert.StartsWith("FAKESMTP-25013: ", e.ToString());
        }

        [Fact]
        public void Check_MissingFileAndNotPfx_AreRejected()
        {
            Assert.Contains("does not exist", Assert.Single(PfxCertificateCheck.Validate(Path.Combine(dir, "brak.pfx"), PfxPassword, DateTime.UtcNow, out _)).Detail);
            string text = Path.Combine(dir, "tekst.pfx");
            File.WriteAllText(text, "to nie jest PFX");
            Assert.Contains("PKCS#12", Assert.Single(PfxCertificateCheck.Validate(text, PfxPassword, DateTime.UtcNow, out _)).Detail);
        }

        [Fact]
        public void Check_NoPrivateKey_Expired_NotYetValid_ClientOnly_AreRejected()
        {
            Assert.Contains("no private key", Assert.Single(PfxCertificateCheck.Validate(CreatePfx("nokey.pfx", noKey: true).Path, PfxPassword, DateTime.UtcNow, out _)).Detail);
            Assert.Contains("expired on", Assert.Single(PfxCertificateCheck.Validate(CreatePfx("old.pfx", from: -30, to: -1).Path, PfxPassword, DateTime.UtcNow, out _)).Detail);
            Assert.Contains("not valid until", Assert.Single(PfxCertificateCheck.Validate(CreatePfx("future.pfx", from: 2, to: 30).Path, PfxPassword, DateTime.UtcNow, out _)).Detail);
            Assert.Contains("Server Authentication", Assert.Single(PfxCertificateCheck.Validate(CreatePfx("client.pfx", eku: new[] { "1.3.6.1.5.5.7.3.2" }).Path, PfxPassword, DateTime.UtcNow, out _)).Detail);
        }

        [Fact]
        public void Check_ExpiringWithin30Days_IsFlagged()
        {
            Assert.Empty(PfxCertificateCheck.Validate(CreatePfx("soon.pfx", to: 10).Path, PfxPassword, DateTime.UtcNow, out var info));
            Assert.True(info.ExpiresSoon);
        }

        private (string Path, string Thumbprint) CreatePfx(string name, string[] eku = null, int from = -1, int to = 365, bool noKey = false, bool ecdsa = false)
        {
            eku ??= new[] { PfxCertificateCheck.ServerAuthenticationOid };
            using AsymmetricAlgorithm key = ecdsa ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : RSA.Create(2048);
            var request = ecdsa
                ? new CertificateRequest("CN=mail.example.test", (ECDsa)key, HashAlgorithmName.SHA256)
                : new CertificateRequest("CN=mail.example.test", (RSA)key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (eku.Length > 0)
            {
                var oids = new OidCollection();
                foreach (string o in eku) oids.Add(new Oid(o));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, false));
            }

            var now = DateTimeOffset.UtcNow;
            using var cert = request.CreateSelfSigned(now.AddDays(from), now.AddDays(to));
            byte[] pfx = noKey
                ? X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert)).Export(X509ContentType.Pfx, PfxPassword)
                : cert.Export(X509ContentType.Pfx, PfxPassword);
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, pfx);
            return (path, cert.Thumbprint);
        }
    }
}
