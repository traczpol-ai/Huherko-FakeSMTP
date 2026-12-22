using System.Linq;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Html;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>
    /// Audit stage 11 (S11-001..003): differences between HtmlAgilityPack and a browser that let active content or a remote address
    /// through the sanitizer. Every vector was confirmed in Chromium before the fix.
    /// </summary>
    public class HtmlSanitizerParserDifferenceTests
    {
        private static string Clean(string html) => MessageHtmlSanitizer.Sanitize(html).Html;

        [Theory]
        [InlineData("<%<img src=x onerror=alert(1)>%>")]
        [InlineData("<%<script>alert(1)</script>%>")]
        [InlineData("a<%\"'<img src=x onerror=alert(1)>")]
        public void ServerSideCodeBlock_CannotCarryMarkup(string html)
        {
            string result = Clean(html);

            result.Should().NotContain("<img").And.NotContain("<script");
        }

        [Theory]
        [InlineData("<a href=\"javascript&colon;alert(1)\">x</a>")]
        [InlineData("<a href=\"java&Tab;script&colon;alert(1)\">x</a>")]
        [InlineData("<a href=\"java&NewLine;script&colon;alert(1)\">x</a>")]
        [InlineData("<a href=\"javascript&#58alert(1)\">x</a>")]
        [InlineData("<a href=\"&#x6A&#x61vascript:alert(1)\">x</a>")]
        [InlineData("<a href=\"&#0000106avascript:alert(1)\">x</a>")]
        public void CharacterReferences_CannotHideTheScheme(string html)
        {
            // Either the link is gone, or the reference is escaped, so that a browser reads it as plain text.
            string result = Clean(html);

            System.Net.WebUtility.HtmlDecode(result.Replace("&amp;", "[amp]")).Should().NotContainEquivalentOf("javascript:");
            result.Should().NotMatchRegex("&(colon|Tab|NewLine|#)");
        }

        [Theory]
        [InlineData("<meta http-equiv=\"refresh\" http-equiv=\"content-type\" content=\"0;url=http://remote.example/\">")]
        [InlineData("<meta http-equiv=\"content-type\" http-equiv=\"refresh\" content=\"0;url=http://remote.example/\">")]
        public void DuplicatedHttpEquiv_IsRemoved(string html) => Clean(html).Should().NotContain("<meta");

        [Theory]
        [InlineData("<div style=\"background:url(//remote.example/a\">x</div>")]
        [InlineData("<div style=\"background:url('//remote.example/a\">x</div>")]
        [InlineData("<style>*{background:url('//remote.example/a</style>")]
        [InlineData("<style>*{background:url(//remote.example/a</style>")]
        [InlineData("<div style=\"background:url&lpar;//remote.example/a)\">x</div>")]
        public void UnterminatedOrEncodedUrl_IsNotLoaded(string html)
        {
            string result = Clean(html);

            result.Should().NotMatchRegex("(?i)url\\([^)]*remote");
            result.Should().NotContain("&lpar;");
        }

        [Theory]
        [InlineData("<p>1 &lt; 2 &amp; 3</p>")]
        [InlineData("<a href=\"https://example.com/?a=1\">link</a>")]
        [InlineData("<div style=\"color:red\">x</div>")]
        [InlineData("<title>Report</title>")]
        [InlineData("<img src=\"data:image/png;base64,AAAA\">")]
        public void OrdinaryContent_IsUnchanged(string html)
        {
            var result = MessageHtmlSanitizer.Sanitize(html);

            result.Html.Should().Be(html);
            result.Modified.Should().BeFalse();
        }

        [Theory]
        [InlineData("https://example.com/?a=1&b=2")]
        [InlineData("https://example.com/?a=1&amp;b=2")]
        [InlineData("https://example.com/?a=1&copy=2")]
        public void QueryStringLinks_KeepTheirTarget(string href)
        {
            string result = Clean($"<a href=\"{href}\">x</a>");

            string target = result.Split('"')[1];
            target.Replace("&amp;", "&").Should().Be(href.Replace("&amp;", "&"));
        }

        [Fact]
        public void TextWithLessThan_RendersTheSame() =>
            Clean("<p>a < b</p>").Should().Be("<p>a &lt; b</p>");

        [Fact]
        public void EmptyAndNullInput_AreAccepted()
        {
            Clean(null).Should().BeEmpty();
            Clean("").Should().BeEmpty();
            Clean(string.Concat(Enumerable.Repeat("<%", 5000))).Should().NotContain("<%");
        }
    }
}
