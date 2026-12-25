using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 10c (ADR-011, ADR-029). Wcześniej (etap 2) podgląd HTML wiadomości (messageviewhtml.vue)
    /// i podgląd części (messagepartpreview.vue) renderowały niezaufaną treść w &lt;iframe&gt; bez atrybutu sandbox.
    /// Teraz każdy taki iframe ma sandbox bez allow-scripts i bez allow-same-origin. Jedyny wyjątek to podgląd PDF
    /// (data-preview="pdf"): wbudowana przeglądarka PDF nie działa w ramce z sandbox, a serwer wysyła PDF z typem
    /// application/pdf i nosniff (testy w Controllers/MessageHtmlSecurityTests).
    ///
    /// Test statyczny: czyta pliki .vue z drzewa źródeł (frontend nie ma działającego jest, patrz BASELINE.md).
    /// Zachowanie w przeglądarce: E2E E2ETests_WebUI_SafeHtmlRendering.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 10c")]
    [Trait(SecurityGapTraits.GapRequirement, "30")]
    public class HtmlIframeWithoutSandboxTests
    {
        private static string FindComponent(string fileName)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "HuherkoFakeSmtp.sln")))
            {
                dir = dir.Parent;
            }

            Assert.True(dir != null, "Nie znaleziono katalogu głównego repo (HuherkoFakeSmtp.sln).");
            var path = Path.Combine(dir.FullName, "Huherko.FakeSmtp", "ClientApp", "src", "components", fileName);
            Assert.True(File.Exists(path), $"Brak pliku {path}");
            return File.ReadAllText(path);
        }

        [Theory]
        [InlineData("messageviewhtml.vue")]
        [InlineData("messagepartpreview.vue")]
        public void MessageIframe_HasSandbox_WithoutScriptsAndSameOrigin(string component)
        {
            var source = FindComponent(component);
            var iframes = Regex.Matches(source, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase);

            Assert.NotEmpty(iframes);
            foreach (Match iframe in iframes)
            {
                if (iframe.Value.Contains("data-preview=\"pdf\"") || iframe.Value.Contains("data-preview=\"host\""))
                {
                    continue; // the host page has its own test below
                }

                var sandbox = Regex.Match(iframe.Value, @"\ssandbox=""([^""]*)""");
                Assert.True(sandbox.Success, $"iframe bez sandbox: {iframe.Value}");
                Assert.DoesNotContain("allow-scripts", sandbox.Groups[1].Value);
                Assert.DoesNotContain("allow-same-origin", sandbox.Groups[1].Value);
                Assert.DoesNotContain("allow-forms", sandbox.Groups[1].Value);
                Assert.DoesNotContain("allow-top-navigation", sandbox.Groups[1].Value);
            }
        }

        [Fact]
        public void HostPage_RunsNoScripts_AndKeepsTheMessageInAnOpaqueOrigin()
        {
            var hostFrame = Regex.Match(FindComponent("messageviewhtml.vue"), @"<iframe\b[^>]*data-preview=""host""[^>]*>", RegexOptions.IgnoreCase);
            Assert.True(hostFrame.Success);
            Assert.DoesNotContain("allow-scripts", hostFrame.Value);
            Assert.DoesNotContain("allow-forms", hostFrame.Value);
            Assert.DoesNotContain("allow-top-navigation", hostFrame.Value);

            var page = FindComponent(Path.Combine("..", "..", "public", "preview-frame.html"));
            var inner = Assert.Single(Regex.Matches(page, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase));
            Assert.Contains(@"sandbox=""allow-popups allow-popups-to-escape-sandbox""", inner.Value);
            Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void OnlyPdfPreview_IsWithoutSandbox()
        {
            var source = FindComponent("messagepartpreview.vue");
            var pdfFrames = Regex.Matches(source, @"<iframe\b[^>]*data-preview=""pdf""[^>]*>", RegexOptions.IgnoreCase);

            Assert.Single(pdfFrames);
            Assert.Contains("v-if=\"isPreviewable && contentUrl && isPdf\"", source);
        }

        [Fact]
        public void HtmlView_DoesNotTouchFrameDocument()
        {
            // Bez allow-same-origin contentDocument jest null; kod, który by go używał, kusiłby do dodania
            // allow-same-origin z powrotem.
            var source = FindComponent("messageviewhtml.vue");

            Assert.DoesNotContain("contentDocument", source);
            Assert.DoesNotContain("contentWindow", source);
        }
    }
}
