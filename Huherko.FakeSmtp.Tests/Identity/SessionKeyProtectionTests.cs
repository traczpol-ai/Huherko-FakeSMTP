using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>ADR-098: the session keys are encrypted with a certificate outside Windows.</summary>
    [UnsupportedOSPlatform("windows")]
    public sealed class SessionKeyProtectionTests : IDisposable
    {
        private readonly string root;
        private readonly LogCollector log = new();

        private string DataDirectory => Path.Join(root, "data");
        private string CertificateDirectory => Path.Join(root, "certificate");
        private string CertificateFile => Path.Join(CertificateDirectory, SessionKeyProtection.CertificateFileName);

        public SessionKeyProtectionTests()
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows the system encrypts the keys.");
            root = Directory.CreateTempSubdirectory("session-keys-").FullName;
            Directory.CreateDirectory(DataDirectory);
        }

        public void Dispose() => Directory.Delete(root, true);

        [Fact]
        public void FirstStart_CreatesACertificateOnlyForTheOwner_AndEncryptsTheKeys()
        {
            Start().Protect("session");

            File.GetUnixFileMode(CertificateFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(CertificateDirectory).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.GetFiles(CertificateDirectory).Should().ContainSingle("no temporary file stays");
            string key = File.ReadAllText(KeyFiles().Should().ContainSingle().Subject);
            key.Should().Contain("EncryptedData").And.NotContain("masterKey");
            log.Warnings.Should().BeEmpty();
        }

        [Fact]
        public void NextStart_KeepsTheSessions()
        {
            string session = Start().Protect("session");
            byte[] certificate = File.ReadAllBytes(CertificateFile);

            Start().Unprotect(session).Should().Be("session");

            File.ReadAllBytes(CertificateFile).Should().Equal(certificate);
            KeyFiles().Should().ContainSingle();
        }

        [Fact]
        public void LostCertificate_IsReplaced_AndOldSessionsEnd()
        {
            string session = Start().Protect("session");
            File.Delete(CertificateFile);

            IDataProtector protector = Start();

            protector.Invoking(p => p.Unprotect(session)).Should().Throw<CryptographicException>();
            protector.Unprotect(protector.Protect("new")).Should().Be("new");
            KeyFiles().Should().ContainSingle();
            log.Warnings.Should().BeEmpty();
        }

        [Fact]
        public void ReadableKey_IsNotUsedAnyMore()
        {
            var services = new ServiceCollection();
            services.AddDataProtection().SetApplicationName("HuherkoFakeSMTP").PersistKeysToFileSystem(new DirectoryInfo(KeyDirectory));
            string session = Protector(services).Protect("session");
            File.ReadAllText(KeyFiles().Single()).Should().Contain("masterKey");

            Start().Invoking(p => p.Unprotect(session)).Should().Throw<CryptographicException>();

            File.ReadAllText(KeyFiles().Should().ContainSingle().Subject).Should().NotContain("masterKey");
        }

        [Fact]
        public void OwnCertificate_IsUsed_AndItsReplacementEndsTheSessions()
        {
            string first = CreatePfx("first.pfx", "secret-1");
            string second = CreatePfx("second.pfx", "secret-2");

            string session = Start(first, "secret-1").Protect("session");
            Start(first, "secret-1").Unprotect(session).Should().Be("session");
            Directory.Exists(CertificateDirectory).Should().BeFalse("no certificate of the program is needed");

            Start(second, "secret-2").Invoking(p => p.Unprotect(session)).Should().Throw<CryptographicException>();
            KeyFiles().Should().ContainSingle();
            log.Warnings.Should().BeEmpty();
        }

        [Theory]
        [InlineData("own.pfx", "wrong")]
        [InlineData("missing.pfx", "secret")]
        [InlineData("public.cer", "")]
        public void OwnCertificateThatCannotBeUsed_StopsTheStart_WithoutThePasswordInTheMessage(string file, string password)
        {
            string pfx = CreatePfx("own.pfx", "secret");
            using (X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, "secret"))
            {
                File.WriteAllBytes(Path.Join(root, "public.cer"), certificate.Export(X509ContentType.Cert));
            }

            string path = Path.Join(root, file);
            Exception error = this.Invoking(t => t.Start(path, password)).Should().Throw<SessionKeyCertificateException>().Which;

            error.Message.Should().Contain(path).And.NotContain("wrong").And.NotContain("secret");
            Directory.Exists(KeyDirectory).Should().BeFalse();
        }

        [Fact]
        public void DirectoryThatCannotBeUsed_KeepsTheKeysInMemory_NeverReadableOnTheDisk()
        {
            File.WriteAllText(CertificateDirectory, "a file, not a directory");

            IDataProtector protector = Start();

            protector.Unprotect(protector.Protect("session")).Should().Be("session");
            Directory.Exists(KeyDirectory).Should().BeFalse();
            log.Warnings.Should().ContainSingle().Which.Should().Contain("CertificateDirectory");
        }

        [Theory]
        [InlineData("damaged")]
        [InlineData("")]
        public void DamagedCertificateOfTheProgram_IsReportedWithItsPath(string content)
        {
            Directory.CreateDirectory(CertificateDirectory);
            File.WriteAllText(CertificateFile, content);

            Start().Protect("session");

            File.ReadAllText(CertificateFile).Should().Be(content);
            log.Warnings.Should().ContainSingle().Which.Should().Contain(CertificateFile);
        }

        [Fact]
        public void CertificateInsideTheDataDirectory_GivesAWarning()
        {
            Start(certificateDirectory: Path.Join(DataDirectory, "certificate")).Protect("session");

            log.Warnings.Should().ContainSingle().Which.Should().Contain("inside the data directory");
        }

        private string KeyDirectory => Path.Join(DataDirectory, SessionKeyProtection.KeyDirectoryName);

        private string[] KeyFiles() => Directory.GetFiles(KeyDirectory);

        private IDataProtector Start(string certificatePath = null, string password = null, string certificateDirectory = null)
        {
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
            {
                ["SessionKeys:CertificatePath"] = certificatePath,
                ["SessionKeys:CertificatePassword"] = password,
                ["SessionKeys:CertificateDirectory"] = certificateDirectory ?? CertificateDirectory
            }).Build();
            var services = new ServiceCollection();
            using Logger logger = new LoggerConfiguration().WriteTo.Sink(log).CreateLogger();
            new SessionKeyProtection(configuration, DataDirectory, logger).AddTo(services);
            return Protector(services);
        }

        private static IDataProtector Protector(IServiceCollection services) =>
            services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("test");

        private string CreatePfx(string name, string password)
        {
            using RSA key = RSA.Create(2048);
            using X509Certificate2 certificate = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            string path = Path.Join(root, name);
            File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, password));
            return path;
        }

        private sealed class LogCollector : ILogEventSink
        {
            public List<string> Warnings { get; } = new();

            public void Emit(LogEvent logEvent)
            {
                if (logEvent.Level >= LogEventLevel.Warning)
                {
                    Warnings.Add(logEvent.RenderMessage());
                }
            }
        }
    }
}
