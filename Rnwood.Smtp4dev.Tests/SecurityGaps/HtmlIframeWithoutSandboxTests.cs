using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// LUKA: podgląd HTML wiadomości (messageviewhtml.vue) i podgląd części (messagepartpreview.vue)
    /// renderują niezaufaną treść w &lt;iframe&gt; bez atrybutu sandbox.
    /// Docelowo (wym. 30 w GAP-ANALYSIS, decyzja w ARCHITECTURE-DECISIONS: iframe sandbox="" + CSP; etap jeszcze nieprzypisany w mapie): każdy z tych iframe ma sandbox.
    ///
    /// Test statyczny: czyta pliki .vue z drzewa źródeł (frontend nie ma działającego jest, patrz BASELINE.md).
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Nieprzypisany (wym. 30)")]
    [Trait(SecurityGapTraits.GapRequirement, "30")]
    public class HtmlIframeWithoutSandboxTests
    {
        private static string FindComponent(string fileName)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "smtp4dev.sln")))
            {
                dir = dir.Parent;
            }

            Assert.True(dir != null, "Nie znaleziono katalogu głównego repo (smtp4dev.sln).");
            var path = Path.Combine(dir.FullName, "Rnwood.Smtp4dev", "ClientApp", "src", "components", fileName);
            Assert.True(File.Exists(path), $"Brak pliku {path}");
            return File.ReadAllText(path);
        }

        [Theory]
        [InlineData("messageviewhtml.vue")]
        [InlineData("messagepartpreview.vue")]
        public void SecurityGap_MessageIframe_HasNoSandboxAttribute(string component)
        {
            var source = FindComponent(component);
            var iframes = Regex.Matches(source, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase);

            Assert.NotEmpty(iframes);
            foreach (Match iframe in iframes)
            {
                // OBECNIE: brak sandbox. DOCELOWO: Assert.Matches(@"\bsandbox\b", iframe.Value).
                Assert.DoesNotMatch(@"\bsandbox\b", iframe.Value);
            }
        }
    }
}
