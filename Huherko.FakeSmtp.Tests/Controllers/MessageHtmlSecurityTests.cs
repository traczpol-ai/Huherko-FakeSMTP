using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Html;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Controllers
{
    /// <summary>
    /// Etap 10c (ADR-011, ADR-029): endpoint HTML wiadomości zawsze sanitizuje dla zwykłego użytkownika, wyłączyć
    /// sanitizację może tylko Administrator, odpowiedzi mają CSP i nosniff, a części spoza listy bezpiecznych typów
    /// są wysyłane jako załącznik.
    /// </summary>
    public class MessageHtmlSecurityTests : IDisposable
    {
        private const string DangerousHtml =
            "<html><head><style>body{background:url(http://evil.example/bg.png)}</style></head><body>" +
            "<p id=\"visible\">Hello</p>" +
            "<script>document.write('pwned')</script>" +
            "<iframe src=\"http://evil.example/frame\"></iframe>" +
            "<img src=\"http://evil.example/track.gif\">" +
            "<img src=\"cid:logo\">" +
            "</body></html>";

        private readonly AclWorld world = new AclWorld();
        private AppUser alice;
        private AppUser admin;
        private Guid message;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
            message = await world.AddMessage(new TestMessageSpec
            {
                Subject = "dangerous",
                Recipients = new[] { "alice@example.com" },
                WithAttachment = true,
                HtmlBody = DangerousHtml,
                Attachments = new[]
                {
                    ("page.html", "text/html", Encoding.UTF8.GetBytes("<script>alert(1)</script>")),
                    ("tool.exe", "application/x-msdownload", new byte[] { 0x4d, 0x5a }),
                    ("doc.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.4")),
                },
            });
        }

        private static void ShouldBeSanitised(string html)
        {
            html.Should().Contain("Hello");
            html.Should().NotContain("<script");
            html.Should().NotContain("<iframe");
            html.Should().NotContain("evil.example");
        }

        [Fact]
        public async Task User_GetsSanitisedHtml_WithSecurityHeaders()
        {
            await Seed();
            var controller = world.MessagesControllerFor(alice);

            var result = await controller.GetMessageHtml(message);

            ShouldBeSanitised(result.Value);
            result.Value.Should().Contain("<img src=\"data:image/png;base64,", "obraz cid: jest osadzony jako data:");
            var headers = controller.HttpContext.Response.Headers;
            headers["Content-Security-Policy"].ToString().Should().Be(ContentSecurityHeaders.UntrustedContentPolicy);
            headers["Content-Security-Policy"].ToString().Should().Contain("default-src 'none'").And.Contain("sandbox").And.Contain("frame-src 'none'");
            headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
            headers[ContentSecurityHeaders.SanitizedHeader].ToString().Should().Be("true");
            headers[ContentSecurityHeaders.ModifiedHeader].ToString().Should().Be("true");
            headers["Cache-Control"].ToString().Should().Contain("no-cache");
        }

        [Fact]
        public async Task User_CannotDisableSanitisation_Explicitly()
        {
            await Seed();

            var result = await world.MessagesControllerFor(alice).GetMessageHtml(message, sanitize: false);

            result.Result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        }

        [Fact]
        public async Task User_IsNotAffectedByGlobalDisableMessageSanitisation()
        {
            await Seed();

            var controller = world.MessagesControllerFor(alice, new ServerOptions { DisableMessageSanitisation = true });
            var result = await controller.GetMessageHtml(message);

            ShouldBeSanitised(result.Value);
            controller.HttpContext.Response.Headers[ContentSecurityHeaders.SanitizedHeader].ToString().Should().Be("true");
        }

        [Fact]
        public async Task Administrator_GetsSanitisedHtmlByDefault()
        {
            await Seed();

            var result = await world.MessagesControllerFor(admin, new ServerOptions()).GetMessageHtml(message);

            ShouldBeSanitised(result.Value);
        }

        [Fact]
        public async Task Administrator_CanRequestOriginalHtml_StillWithCspHeader()
        {
            await Seed();
            var controller = world.MessagesControllerFor(admin);

            var result = await controller.GetMessageHtml(message, sanitize: false);

            result.Value.Should().Contain("<script>").And.Contain("evil.example");
            result.Value.Should().Contain("<img src=\"data:image/png;base64,").And.NotContain("cid:logo");
            controller.HttpContext.Response.Headers[ContentSecurityHeaders.SanitizedHeader].ToString().Should().Be("false");
            controller.HttpContext.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("sandbox");
        }

        [Fact]
        public async Task Administrator_WithGlobalDisableMessageSanitisation_GetsOriginal_UnlessAskingForSanitised()
        {
            await Seed();
            var options = new ServerOptions { DisableMessageSanitisation = true };

            (await world.MessagesControllerFor(admin, options).GetMessageHtml(message)).Value.Should().Contain("<script>");
            ShouldBeSanitised((await world.MessagesControllerFor(admin, options).GetMessageHtml(message, sanitize: true)).Value);
        }

        private async Task<(FileStreamResult Result, IHeaderDictionary Headers)> GetPart(AppUser user, string fileName, bool download)
        {
            var controller = world.MessagesControllerFor(user);
            var parts = (await controller.GetMessage(message)).Parts.Flatten(p => p.ChildParts).SelectMany(p => p.Attachments);
            var part = parts.Single(p => p.FileName == fileName);
            controller = world.MessagesControllerFor(user);
            var result = await controller.GetPartContent(message, part.Id, download);
            return (result, controller.HttpContext.Response.Headers);
        }

        [Fact]
        public async Task PartContent_HtmlInline_HasSandboxCspAndNoSniff()
        {
            await Seed();

            var (result, headers) = await GetPart(alice, "page.html", download: false);

            result.ContentType.Should().Be("text/html");
            result.FileDownloadName.Should().BeNullOrEmpty();
            headers["Content-Security-Policy"].ToString().Should().Contain("sandbox").And.Contain("default-src 'none'");
            headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        }

        [Theory]
        [InlineData("page.html")]
        [InlineData("tool.exe")]
        [InlineData("doc.pdf")]
        [InlineData("secret.txt")]
        public async Task PartContent_Download_IsAlwaysAttachment(string fileName)
        {
            await Seed();

            var (result, headers) = await GetPart(alice, fileName, download: true);

            result.FileDownloadName.Should().Be(fileName, "FileDownloadName = Content-Disposition: attachment");
            headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        }

        [Fact]
        public async Task PartContent_UnsafeType_IsAttachmentEvenWithoutDownloadFlag()
        {
            await Seed();

            var (result, headers) = await GetPart(alice, "tool.exe", download: false);

            result.FileDownloadName.Should().Be("tool.exe");
            headers["Content-Security-Policy"].ToString().Should().Contain("sandbox");
        }

        [Fact]
        public async Task PartContent_PdfInline_HasNoSniffButNoSandboxCsp()
        {
            await Seed();

            var (result, headers) = await GetPart(alice, "doc.pdf", download: false);

            result.ContentType.Should().Be("application/pdf");
            result.FileDownloadName.Should().BeNullOrEmpty();
            headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
            headers.ContainsKey("Content-Security-Policy").Should().BeFalse();
        }
    }
}
