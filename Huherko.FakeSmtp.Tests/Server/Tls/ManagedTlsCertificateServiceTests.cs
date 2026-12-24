using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Tls;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.TestHelpers;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Tls
{
    /// <summary>ADR-047: sprawdzanie, zapis i przywracanie certyfikatu TLS wgranego w panelu administratora.</summary>
    public sealed class ManagedTlsCertificateServiceTests : IDisposable
    {
        private const string Password = "Pfx-Haslo-Testowe-2026!";
        private readonly string dataDir = Path.Combine(Path.GetTempPath(), "fakesmtp-tls-" + Guid.NewGuid().ToString("N"));
        private readonly IHostingEnvironmentHelper hosting = Substitute.For<IHostingEnvironmentHelper>();
        private ServerOptions options = new() { HostName = "mail.example.test", TlsMode = TlsMode.StartTls };

        public ManagedTlsCertificateServiceTests()
        {
            Directory.CreateDirectory(dataDir);
            hosting.GetEditableSettingsFilePath().Returns(Path.Combine(dataDir, "appsettings.json"));
            hosting.SettingsAreEditable.Returns(true);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(dataDir, true);
            }
            catch (IOException)
            {
            }
        }

        private string SettingsPath => Path.Combine(dataDir, "appsettings.json");

        private ManagedTlsCertificateService Service() => new(new TestOptionsMonitor<ServerOptions>(options), hosting);

        [Fact]
        public void Validate_ValidPfxWithPassword_ReturnsDetailsWithoutChanges()
        {
            using var cert = TlsTestCertificates.Rsa();

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeTrue(string.Join("; ", result.Errors));
            result.Applied.Should().BeFalse();
            result.Certificate.Thumbprint.Should().Be(cert.Thumbprint);
            result.Certificate.Subject.Should().Be("CN=mail.example.test");
            result.Certificate.DnsNames.Should().Equal("mail.example.test");
            result.Certificate.MatchesHostName.Should().BeTrue();
            result.Certificate.HasPrivateKey.Should().BeTrue();
            result.Certificate.KeySize.Should().Be(2048);
            Directory.Exists(Path.Combine(dataDir, "tls")).Should().BeFalse();
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Fact]
        public void Validate_PfxWithoutPassword_IsAccepted()
        {
            using var cert = TlsTestCertificates.Rsa();

            Service().Validate(TlsTestCertificates.Pfx(cert, null), "").Valid.Should().BeTrue();
        }

        [Fact]
        public void Validate_Ecdsa_IsAccepted()
        {
            using var cert = TlsTestCertificates.Ecdsa();

            Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password).Valid.Should().BeTrue();
        }

        [Fact]
        public void Validate_WrongPassword_IsRejectedWithoutEchoingPassword()
        {
            using var cert = TlsTestCertificates.Rsa();

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), "Zle-Haslo-123");

            result.Valid.Should().BeFalse();
            result.Errors.Should().ContainSingle().Which.Should().Contain("password is incorrect");
            string.Join(" ", result.Errors).Should().NotContain("Zle-Haslo-123").And.NotContain(Password);
            result.Certificate.Should().BeNull();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(100)]
        public void Validate_NotAPfx_IsRejected(int size)
        {
            byte[] bytes = size == 0 ? Array.Empty<byte>() : RandomNumberGenerator.GetBytes(size);

            Service().Validate(bytes, "").Valid.Should().BeFalse();
        }

        [Fact]
        public void Validate_PemCertificate_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa();
            byte[] pem = System.Text.Encoding.ASCII.GetBytes(cert.ExportCertificatePem());

            var result = Service().Validate(pem, "");

            result.Valid.Should().BeFalse();
            result.Errors.Single().Should().Contain("not a PFX");
        }

        [Fact]
        public void Validate_TooLarge_IsRejected()
        {
            var result = Service().Validate(new byte[ManagedTlsCertificateService.MaxFileBytes + 1], "");

            result.Valid.Should().BeFalse();
            result.Errors.Single().Should().Contain("too large");
        }

        [Fact]
        public void Validate_PfxWithoutPrivateKey_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa();
            using var publicOnly = X509CertificateLoader.LoadCertificate(cert.RawData);
            byte[] pfx = new X509Certificate2Collection { publicOnly }.Export(X509ContentType.Pkcs12, Password);

            var result = Service().Validate(pfx, Password);

            result.Valid.Should().BeFalse();
            result.Errors.Single().Should().Contain("private key");
        }

        [Fact]
        public void Validate_Expired_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa(notBefore: DateTimeOffset.UtcNow.AddDays(-30), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains("expired"));
            result.Certificate.IsExpired.Should().BeTrue();
        }

        [Fact]
        public void Validate_NotYetValid_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa(notBefore: DateTimeOffset.UtcNow.AddDays(2), notAfter: DateTimeOffset.UtcNow.AddDays(300));

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains("not valid yet"));
        }

        [Fact]
        public void Validate_ClientAuthOnly_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa(eku: TlsTestCertificates.ClientAuth);

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains("Server Authentication"));
        }

        [Fact]
        public void Validate_ShortRsaKey_IsRejected()
        {
            using var cert = TlsTestCertificates.Rsa(keySize: 1024);

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains("too short"));
        }

        [Fact]
        public void Validate_ExpiringSoonAndOtherHost_AreWarnings()
        {
            options = options with { HostName = "other.example.test" };
            using var cert = TlsTestCertificates.Rsa(notAfter: DateTimeOffset.UtcNow.AddDays(10));

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeTrue();
            result.Certificate.ExpiresSoon.Should().BeTrue();
            result.Certificate.MatchesHostName.Should().BeFalse();
            result.Warnings.Should().Contain(w => w.Contains("expires in"))
                .And.Contain(w => w.Contains("host name"))
                .And.Contain(w => w.Contains("self-signed"));
        }

        [Fact]
        public void Validate_TlsOff_WarnsThatCertificateIsUnused()
        {
            options = options with { TlsMode = TlsMode.None, Pop3TlsMode = TlsMode.None, ImapTlsMode = TlsMode.None };
            using var cert = TlsTestCertificates.Rsa();

            var result = Service().Validate(TlsTestCertificates.Pfx(cert, Password), Password);

            result.Valid.Should().BeTrue();
            result.Warnings.Should().Contain(w => w.Contains("TLS is turned off"));
        }

        [Fact]
        public void Apply_SavesPfxWithoutPasswordAndSetsSettingKeepingOtherSettings()
        {
            File.WriteAllText(SettingsPath, "{\"ServerOptions\":{\"Port\":2525,\"TlsCertificateStoreThumbprint\":\"ABCDEF\"},\"RelayOptions\":{\"SmtpServer\":\"relay.example\"}}");
            options = options with { TlsCertificateStoreThumbprint = "ABCDEF" };
            var (ca, leaf) = TlsTestCertificates.Chain();
            using (ca)
            using (leaf)
            {
                var result = Service().Apply(TlsTestCertificates.Pfx(leaf, Password, ca), Password, out var previous, out var status);

                result.Valid.Should().BeTrue(string.Join("; ", result.Errors));
                result.Applied.Should().BeTrue();
                previous.Source.Should().Be(TlsCertificateSources.Store);
                status.Source.Should().Be(TlsCertificateSources.Uploaded);
                status.FallbackSource.Should().Be(TlsCertificateSources.Store);
                status.Certificate.Thumbprint.Should().Be(leaf.Thumbprint);
                status.Certificate.ChainCertificates.Should().Be(1);
                status.CanRestore.Should().BeTrue();

                string expectedRelative = "tls/uploaded-" + leaf.Thumbprint + ".pfx";
                var json = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
                json["ServerOptions"]!["TlsManagedCertificate"]!.GetValue<string>().Should().Be(expectedRelative);
                json["ServerOptions"]!["Port"]!.GetValue<int>().Should().Be(2525);
                json["ServerOptions"]!["TlsCertificateStoreThumbprint"]!.GetValue<string>().Should().Be("ABCDEF");
                json["RelayOptions"]!["SmtpServer"]!.GetValue<string>().Should().Be("relay.example");
                File.ReadAllText(SettingsPath).Should().NotContain(Password);

                string saved = Path.Combine(dataDir, "tls", "uploaded-" + leaf.Thumbprint + ".pfx");
                using var loaded = Huherko.FakeSmtp.Server.CertificateHelper.LoadCertificate(saved, null);
                loaded.HasPrivateKey.Should().BeTrue();
                loaded.Thumbprint.Should().Be(leaf.Thumbprint);
                Directory.GetFiles(Path.Combine(dataDir, "tls")).Should().ContainSingle();

                if (!OperatingSystem.IsWindows())
                {
                    File.GetUnixFileMode(saved).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    File.GetUnixFileMode(Path.Combine(dataDir, "tls")).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
        }

        [Fact]
        public void Apply_SecondCertificate_ReplacesFirstFile()
        {
            using var first = TlsTestCertificates.Rsa();
            using var second = TlsTestCertificates.Rsa();
            Service().Apply(TlsTestCertificates.Pfx(first, Password), Password, out _, out _);
            options = options with { TlsManagedCertificate = "tls/uploaded-" + first.Thumbprint + ".pfx" };

            Service().Apply(TlsTestCertificates.Pfx(second, null), null, out var previous, out var status);

            previous.Certificate.Thumbprint.Should().Be(first.Thumbprint);
            status.Certificate.Thumbprint.Should().Be(second.Thumbprint);
            Directory.GetFiles(Path.Combine(dataDir, "tls")).Select(Path.GetFileName).Should().Equal("uploaded-" + second.Thumbprint + ".pfx");
        }

        [Fact]
        public void Apply_InvalidFile_ChangesNothing()
        {
            using var cert = TlsTestCertificates.Rsa();

            var result = Service().Apply(TlsTestCertificates.Pfx(cert, Password), "zle", out _, out var status);

            result.Valid.Should().BeFalse();
            result.Applied.Should().BeFalse();
            status.Should().BeNull();
            File.Exists(SettingsPath).Should().BeFalse();
            Directory.Exists(Path.Combine(dataDir, "tls")).Should().BeFalse();
        }

        [Fact]
        public void Apply_SettingsLocked_Throws()
        {
            hosting.SettingsAreEditable.Returns(false);
            using var cert = TlsTestCertificates.Rsa();
            var service = Service();

            service.CanUpload.Should().BeFalse();
            Action act = () => service.Apply(TlsTestCertificates.Pfx(cert, Password), Password, out _, out _);

            act.Should().Throw<InvalidOperationException>();
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Fact]
        public void Restore_RemovesSettingAndFiles_AndFallsBack()
        {
            using var cert = TlsTestCertificates.Rsa();
            Service().Apply(TlsTestCertificates.Pfx(cert, Password), Password, out _, out _);
            options = options with { TlsManagedCertificate = "tls/uploaded-" + cert.Thumbprint + ".pfx" };

            bool changed = Service().Restore(out var previous, out var status);

            changed.Should().BeTrue();
            previous.Source.Should().Be(TlsCertificateSources.Uploaded);
            status.Source.Should().Be(TlsCertificateSources.SelfSigned);
            status.CanRestore.Should().BeFalse();
            JsonNode.Parse(File.ReadAllText(SettingsPath))!["ServerOptions"]!["TlsManagedCertificate"].Should().BeNull();
            Directory.GetFiles(Path.Combine(dataDir, "tls")).Should().BeEmpty();
        }

        [Fact]
        public void Restore_NothingUploaded_ReturnsFalse()
        {
            Service().Restore(out _, out var status).Should().BeFalse();
            status.Source.Should().Be(TlsCertificateSources.SelfSigned);
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Fact]
        public void GetStatus_ConfiguredFile_IsDescribed()
        {
            using var cert = TlsTestCertificates.Rsa();
            string path = Path.Combine(dataDir, "configured.pfx");
            File.WriteAllBytes(path, TlsTestCertificates.Pfx(cert, Password));
            options = options with { TlsCertificate = path, TlsCertificatePassword = Password };

            var status = Service().GetStatus();

            status.Source.Should().Be(TlsCertificateSources.File);
            status.Certificate.Thumbprint.Should().Be(cert.Thumbprint);
            status.Error.Should().BeNull();
            status.CanRestore.Should().BeFalse();
        }

        [Fact]
        public void GetStatus_MissingUploadedFile_ReportsError()
        {
            options = options with { TlsManagedCertificate = "tls/uploaded-MISSING.pfx" };

            var status = Service().GetStatus();

            status.Source.Should().Be(TlsCertificateSources.Uploaded);
            status.Certificate.Should().BeNull();
            status.Error.Should().Contain("missing");
            status.CanRestore.Should().BeTrue();
        }

        [Fact]
        public void GetStatus_NoSelfSignedYet_Warns()
        {
            var status = Service().GetStatus();

            status.Source.Should().Be(TlsCertificateSources.SelfSigned);
            status.Certificate.Should().BeNull();
            status.Warnings.Should().Contain(w => w.Contains("generated"));
        }

        [Theory]
        [InlineData("mail.example.test", "mail.example.test", true)]
        [InlineData("MAIL.example.test", "mail.example.test", true)]
        [InlineData("a.example.test", "*.example.test", true)]
        [InlineData("a.b.example.test", "*.example.test", false)]
        [InlineData("example.test", "*.example.test", false)]
        [InlineData("other.test", "mail.example.test", false)]
        public void MatchesHostName_FollowsRfc6125Wildcards(string host, string san, bool expected)
        {
            ManagedTlsCertificateService.MatchesHostName(host, "ignored", new[] { san }).Should().Be(expected);
        }

        [Fact]
        public void CertificateHelper_UploadedCertificate_TakesPrecedenceOverConfiguredFile()
        {
            using var configured = TlsTestCertificates.Rsa();
            using var uploaded = TlsTestCertificates.Rsa();
            string configuredPath = Path.Combine(dataDir, "configured.pfx");
            string uploadedPath = Path.Combine(dataDir, "uploaded.pfx");
            File.WriteAllBytes(configuredPath, TlsTestCertificates.Pfx(configured, Password));
            File.WriteAllBytes(uploadedPath, TlsTestCertificates.Pfx(uploaded, null));
            var opts = options with { TlsCertificate = configuredPath, TlsCertificatePassword = Password, TlsManagedCertificate = uploadedPath };

            using var smtp = Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificate(opts, Serilog.Log.Logger);
            using var pop3 = Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificateForPop3(opts with { Pop3TlsMode = TlsMode.ImplicitTls }, Serilog.Log.Logger);

            smtp.Thumbprint.Should().Be(uploaded.Thumbprint);
            pop3.Thumbprint.Should().Be(uploaded.Thumbprint);
        }

        [Fact]
        public void CertificateHelper_MissingUploadedFile_FailsClearly()
        {
            var opts = options with { TlsManagedCertificate = Path.Combine(dataDir, "nope.pfx") };

            Action act = () => Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificate(opts, Serilog.Log.Logger);

            act.Should().Throw<FileNotFoundException>().WithMessage("*admin panel*");
        }

        private JsonNode SavedServerOptions() => JsonNode.Parse(File.ReadAllText(SettingsPath))["ServerOptions"];

        [Fact]
        public void ApplyWebHttps_EnableWithHttpsUrlAndRedirect_SavesSettingsKeepingOthers()
        {
            File.WriteAllText(SettingsPath, "{\"ServerOptions\":{\"Port\":2525}}");
            options = options with { Urls = "http://127.0.0.1:5000" };

            var result = Service().ApplyWebHttps(new WebHttpsChange { Enabled = true, Redirect = true, HttpsUrl = "https://*:5443" }, out var previous);

            result.Applied.Should().BeTrue();
            result.RestartRequired.Should().BeTrue();
            previous.WebHttps.Should().BeFalse();
            result.Status.WebHttps.Should().BeTrue();
            result.Status.WebHttpsRedirect.Should().BeTrue();
            result.Status.WebHasHttpsUrl.Should().BeTrue();
            var saved = SavedServerOptions();
            ((bool)saved["WebHttps"]).Should().BeTrue();
            ((bool)saved["WebHttpsRedirect"]).Should().BeTrue();
            ((string)saved["Urls"]).Should().Be("http://127.0.0.1:5000;https://*:5443");
            ((int)saved["Port"]).Should().Be(2525);
        }

        [Fact]
        public void ApplyWebHttps_RedirectWithoutHttpsUrl_IsRejectedAndChangesNothing()
        {
            options = options with { Urls = "http://127.0.0.1:5000" };

            var result = Service().ApplyWebHttps(new WebHttpsChange { Enabled = true, Redirect = true }, out _);

            result.Applied.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains("https://"));
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Theory]
        [InlineData("http://*:5443")]
        [InlineData("https://bad host:5443")]
        [InlineData("ftp://x")]
        public void ApplyWebHttps_InvalidUrl_IsRejected(string url)
        {
            var result = Service().ApplyWebHttps(new WebHttpsChange { Enabled = true, HttpsUrl = url }, out _);

            result.Applied.Should().BeFalse();
            result.Errors.Should().NotBeEmpty();
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Fact]
        public void ApplyWebHttps_Disable_TurnsOffRedirectToo()
        {
            options = options with { Urls = "https://*:5443", WebHttps = true, WebHttpsRedirect = true };

            var result = Service().ApplyWebHttps(new WebHttpsChange { Enabled = false }, out _);

            result.Applied.Should().BeTrue();
            result.RestartRequired.Should().BeFalse();
            ((bool)SavedServerOptions()["WebHttps"]).Should().BeFalse();
            ((bool)SavedServerOptions()["WebHttpsRedirect"]).Should().BeFalse();
        }

        [Fact]
        public void ApplyWebHttps_SettingsLocked_Throws()
        {
            hosting.SettingsAreEditable.Returns(false);

            Action act = () => Service().ApplyWebHttps(new WebHttpsChange { Enabled = true }, out _);

            act.Should().Throw<InvalidOperationException>();
        }
    }
}
