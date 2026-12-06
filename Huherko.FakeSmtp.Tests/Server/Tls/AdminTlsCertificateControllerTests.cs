using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Tls;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Tls
{
    /// <summary>ADR-047: kody odpowiedzi i audyt api/admin/tls-certificate; hasło PFX nie trafia do audytu ani odpowiedzi.</summary>
    public sealed class AdminTlsCertificateControllerTests : IDisposable
    {
        private const string Password = "Pfx-Haslo-Kontroler-2026!";
        private readonly string dataDir = Path.Combine(Path.GetTempPath(), "fakesmtp-tlsc-" + Guid.NewGuid().ToString("N"));
        private readonly IHostingEnvironmentHelper hosting = Substitute.For<IHostingEnvironmentHelper>();
        private readonly List<AuditEntry> audited = new();
        private readonly IAuditLog audit = Substitute.For<IAuditLog>();

        public AdminTlsCertificateControllerTests()
        {
            Directory.CreateDirectory(dataDir);
            hosting.GetEditableSettingsFilePath().Returns(Path.Combine(dataDir, "appsettings.json"));
            hosting.SettingsAreEditable.Returns(true);
            audit.RecordAsync(Arg.Do<AuditEntry>(audited.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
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

        private AdminTlsCertificateController Controller()
        {
            var service = new ManagedTlsCertificateService(
                new TestOptionsMonitor<ServerOptions>(new ServerOptions { HostName = "mail.example.test", TlsMode = TlsMode.StartTls }), hosting);
            return new AdminTlsCertificateController(service, audit)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
        }

        private static TlsCertificateUploadForm Form(byte[] pfx, string password)
        {
            var stream = new MemoryStream(pfx);
            return new TlsCertificateUploadForm
            {
                File = new FormFile(stream, 0, pfx.Length, "file", "cert.pfx"),
                Password = password,
            };
        }

        private static string AuditText(AuditEntry entry) => JsonSerializer.Serialize(entry.Details.ToDictionary(k => k.Key, k => k.Value));

        [Fact]
        public async Task Upload_Valid_AuditsPublicDataOnly()
        {
            using var cert = TlsTestCertificates.Rsa();
            var controller = Controller();

            var response = await controller.Upload(Form(TlsTestCertificates.Pfx(cert, Password), Password));

            var ok = response.Result.Should().BeOfType<OkObjectResult>().Subject;
            var result = ok.Value.Should().BeOfType<TlsCertificateUploadResult>().Subject;
            result.Applied.Should().BeTrue();
            JsonSerializer.Serialize(result).Should().NotContain(Password);
            controller.Response.Headers.CacheControl.ToString().Should().Be("no-store");

            var entry = audited.Should().ContainSingle().Subject;
            entry.Action.Should().Be(AuditActions.TlsCertificateReplaced);
            entry.Outcome.Should().Be(AuditOutcome.Success);
            AuditText(entry).Should().Contain(cert.Thumbprint).And.Contain("previousSource").And.NotContain(Password);
        }

        [Fact]
        public async Task Upload_WrongPassword_Returns400AndAuditsFailure()
        {
            using var cert = TlsTestCertificates.Rsa();

            var response = await Controller().Upload(Form(TlsTestCertificates.Pfx(cert, Password), "Zle-Haslo-Kontrolera"));

            response.Result.Should().BeOfType<BadRequestObjectResult>();
            var entry = audited.Should().ContainSingle().Subject;
            entry.Outcome.Should().Be(AuditOutcome.Failure);
            AuditText(entry).Should().NotContain("Zle-Haslo-Kontrolera").And.NotContain(Password);
            File.Exists(Path.Combine(dataDir, "appsettings.json")).Should().BeFalse();
        }

        [Fact]
        public async Task Validate_DoesNotAuditOrChangeAnything()
        {
            using var cert = TlsTestCertificates.Rsa();

            var response = await Controller().Validate(Form(TlsTestCertificates.Pfx(cert, Password), Password));

            response.Result.Should().BeOfType<OkObjectResult>();
            audited.Should().BeEmpty();
            File.Exists(Path.Combine(dataDir, "appsettings.json")).Should().BeFalse();
        }

        [Fact]
        public async Task Upload_TooLarge_Returns413()
        {
            var response = await Controller().Upload(Form(new byte[ManagedTlsCertificateService.MaxFileBytes + 1], ""));

            response.Result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
            audited.Should().BeEmpty();
        }

        [Fact]
        public async Task Upload_SettingsLocked_Returns409()
        {
            hosting.SettingsAreEditable.Returns(false);
            using var cert = TlsTestCertificates.Rsa();

            var response = await Controller().Upload(Form(TlsTestCertificates.Pfx(cert, Password), Password));

            response.Result.Should().BeOfType<ConflictObjectResult>();
            audited.Should().BeEmpty();
        }

        [Fact]
        public async Task Restore_NothingUploaded_DoesNotAudit()
        {
            var response = await Controller().Restore();

            response.Result.Should().BeOfType<OkObjectResult>();
            audited.Should().BeEmpty();
        }
    }
}
