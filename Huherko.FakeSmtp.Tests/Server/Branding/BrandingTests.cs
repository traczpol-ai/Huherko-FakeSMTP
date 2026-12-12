using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Branding;
using Huherko.FakeSmtp.Service;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Branding
{
    /// <summary>ADR-069: nazwa instancji i logo: walidacja po zawartości, oczyszczanie SVG, trwałość, audyt.</summary>
    public sealed class BrandingTests : IDisposable
    {
        private readonly string dataDir = Path.Combine(Path.GetTempPath(), "fakesmtp-brand-" + Guid.NewGuid().ToString("N"));
        private readonly IHostingEnvironmentHelper hosting = Substitute.For<IHostingEnvironmentHelper>();
        private readonly List<AuditEntry> audited = new();
        private readonly IAuditLog audit = Substitute.For<IAuditLog>();

        public BrandingTests()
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

        private BrandingService Service() => new(hosting);

        private static byte[] Png(int width = 8, int height = 8)
        {
            var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
            foreach (int v in new[] { width, height })
            {
                b.AddRange(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
            }

            b.AddRange(new byte[] { 8, 6, 0, 0, 0, 0, 0, 0, 0 });
            return b.ToArray();
        }

        private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

        [Fact]
        public void Defaults_WhenNothingIsConfigured()
        {
            BrandingView v = Service().GetView();
            v.ProductName.Should().Be("Huherko FakeSMTP");
            v.IsCustomName.Should().BeFalse();
            v.HasLogo.Should().BeFalse();
            v.CanEdit.Should().BeTrue();
            Service().GetLogo().Should().BeNull();
        }

        [Fact]
        public void Name_IsValidated_Trimmed_AndPersistedForNewInstances()
        {
            Service().SetName("  Acme Mail Sink ").Succeeded.Should().BeTrue();
            new BrandingService(hosting).GetView().ProductName.Should().Be("Acme Mail Sink", "nowa instancja serwisu (np. po restarcie) czyta zapisany plik");

            Service().SetName(new string('x', 61)).Succeeded.Should().BeFalse();
            Service().SetName("<script>").Succeeded.Should().BeFalse();
            Service().SetName("tab\there").Succeeded.Should().BeFalse();
            Service().GetView().ProductName.Should().Be("Acme Mail Sink", "odrzucona nazwa nic nie zmienia");

            Service().SetName("   ").Succeeded.Should().BeTrue();
            Service().GetView().IsCustomName.Should().BeFalse("pusta nazwa przywraca domyślną");
        }

        [Fact]
        public void Logo_IsRecognisedByContent_NotByName_AndLimited()
        {
            Service().SetLogo(Png()).Succeeded.Should().BeTrue();
            BrandingLogo logo = Service().GetLogo();
            logo.ContentType.Should().Be("image/png");
            Service().GetView().LogoUrl.Should().StartWith("api/branding/logo?v=");

            Service().SetLogo(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3 }).Succeeded.Should().BeTrue();
            Service().GetLogo().ContentType.Should().Be("image/jpeg");
            File.Exists(Path.Combine(dataDir, "branding", "logo.png")).Should().BeFalse("stare logo jest usuwane");

            Service().SetLogo(Text("MZ\x90\0 not an image")).Succeeded.Should().BeFalse("plik wykonywalny nie jest obrazem");
            Service().SetLogo(Text("<html><script>alert(1)</script></html>")).Succeeded.Should().BeFalse();
            Service().SetLogo(Array.Empty<byte>()).Succeeded.Should().BeFalse();
            Service().SetLogo(new byte[BrandingService.MaxLogoBytes + 1]).Succeeded.Should().BeFalse();
            Service().SetLogo(Png(width: 100000)).Succeeded.Should().BeFalse("absurdalny rozmiar obrazu");
            Service().GetLogo().ContentType.Should().Be("image/jpeg", "odrzucone pliki nie zmieniają zapisanego logo");
        }

        [Fact]
        public void Svg_IsSanitised_ScriptsHandlersAndExternalReferencesAreRemoved()
        {
            string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" onload=\"alert(1)\" width=\"40\" height=\"40\">"
                + "<script>alert(1)</script><style>@import url(http://evil.example/x.css);</style>"
                + "<foreignObject><div xmlns=\"http://www.w3.org/1999/xhtml\">x</div></foreignObject>"
                + "<image href=\"http://evil.example/track.png\"/><a href=\"javascript:alert(1)\"><text>link</text></a>"
                + "<rect width=\"10\" height=\"10\" fill=\"url(http://evil.example/f)\" style=\"fill:red\" onclick=\"x()\"/>"
                + "<use xlink:href=\"http://evil.example/s.svg#a\"/><use href=\"#ok\"/>"
                + "<circle id=\"ok\" r=\"4\" fill=\"#f2a900\"/></svg>";
            string error = BrandingService.SanitizeSvg(Text(svg), out byte[] clean);
            error.Should().BeNull();
            string text = Encoding.UTF8.GetString(clean);

            foreach (string forbidden in new[] { "script", "style>", "foreignObject", "<image", "onload", "onclick", "javascript", "evil.example", "<a " })
            {
                text.Should().NotContain(forbidden);
            }

            text.Should().Contain("<circle").And.Contain("fill=\"#f2a900\"").And.Contain("href=\"#ok\"");
            text.Should().Contain("style=\"fill:red\"", "bezpieczny styl inline zostaje");
        }

        [Fact]
        public void Svg_WithDtdOrWrongRoot_IsRejected()
        {
            BrandingService.SanitizeSvg(Text("<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg xmlns=\"http://www.w3.org/2000/svg\">&x;</svg>"), out _).Should().NotBeNull();
            BrandingService.SanitizeSvg(Text("<html xmlns=\"http://www.w3.org/1999/xhtml\"/>"), out _).Should().NotBeNull();
            BrandingService.SanitizeSvg(Text("<svg>no namespace</svg>"), out _).Should().NotBeNull();
            BrandingService.SanitizeSvg(Text("not xml"), out _).Should().NotBeNull();
        }

        [Fact]
        public void Reset_RemovesNameAndLogo()
        {
            Service().SetName("Acme").Succeeded.Should().BeTrue();
            Service().SetLogo(Png()).Succeeded.Should().BeTrue();
            Service().Reset().Succeeded.Should().BeTrue();
            BrandingView v = Service().GetView();
            v.IsCustomName.Should().BeFalse();
            v.HasLogo.Should().BeFalse();
        }

        [Fact]
        public void ReadOnlyInstance_RefusesChanges_ButStillServesDefaults()
        {
            hosting.SettingsAreEditable.Returns(false);
            BrandingResult result = Service().SetName("Acme");
            result.Succeeded.Should().BeFalse();
            result.NotEditable.Should().BeTrue();
            Service().GetView().CanEdit.Should().BeFalse();
            Service().GetView().ProductName.Should().Be("Huherko FakeSMTP");
        }

        [Fact]
        public async Task AdminController_AuditsChanges_WithHashOfLogoButNotItsContent()
        {
            var controller = new AdminBrandingController(Service(), audit)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };

            (await controller.PutName(new AdminBrandingController.BrandingNameRequest { InstanceName = "Acme" })).Should().BeOfType<OkObjectResult>();
            (await controller.PutName(new AdminBrandingController.BrandingNameRequest { InstanceName = "<b>" })).Should().BeOfType<BadRequestObjectResult>();

            byte[] png = Png();
            var form = new AdminBrandingController.BrandingLogoForm { File = new FormFile(new MemoryStream(png), 0, png.Length, "file", "logo.png") };
            (await controller.PostLogo(form)).Should().BeOfType<OkObjectResult>();
            (await controller.PostLogo(new AdminBrandingController.BrandingLogoForm())).Should().BeOfType<BadRequestObjectResult>();
            (await controller.DeleteLogo()).Should().BeOfType<OkObjectResult>();
            (await controller.Reset()).Should().BeOfType<OkObjectResult>();

            audited.Select(a => a.Action).Should().Contain(new[]
            {
                AuditActions.BrandingNameChanged, AuditActions.BrandingLogoSet, AuditActions.BrandingLogoRemoved, AuditActions.BrandingReset,
            });
            audited.Single(a => a.Action == AuditActions.BrandingLogoSet).Details.Any(kv => Equals(kv.Value, BrandingService.Sha256(png))).Should().BeTrue();
        }

        [Fact]
        public void PublicController_ServesLogoWithHardenedHeaders_And404WithoutLogo()
        {
            var controller = new BrandingController(Service()) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            controller.GetLogo().Should().BeOfType<NotFoundResult>();

            Service().SetLogo(Png()).Succeeded.Should().BeTrue();
            IActionResult result = controller.GetLogo();
            result.Should().BeOfType<FileContentResult>().Which.ContentType.Should().Be("image/png");
            controller.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
            controller.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("default-src 'none'");
            controller.Get().HasLogo.Should().BeTrue();
        }
    }
}
