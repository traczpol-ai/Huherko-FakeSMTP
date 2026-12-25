using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Huherko.FakeSmtp.Server.Html;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (SA-008): the panel CSP is enforced by default and can go back to report-only.</summary>
    public class PanelContentSecurityPolicyTests
    {
        [Theory]
        [InlineData("ReportOnly", "Content-Security-Policy-Report-Only")]
        [InlineData("reportonly", "Content-Security-Policy-Report-Only")]
        [InlineData(null, "Content-Security-Policy")]
        [InlineData("garbage", "Content-Security-Policy")]
        [InlineData("Enforce", "Content-Security-Policy")]
        [InlineData("enforce", "Content-Security-Policy")]
        [InlineData("Off", null)]
        public void Mode_SelectsTheHeader_AndUnknownValuesEnforce(string mode, string header)
        {
            PanelContentSecurityPolicy.HeaderFor(mode).Should().Be(header);
        }

        [Fact]
        public void Policy_RestrictsTheDangerousSources_AndReports()
        {
            string p = PanelContentSecurityPolicy.Policy;
            p.Should().Contain("default-src 'self'").And.Contain("object-src 'none'").And.Contain("base-uri 'self'")
                .And.Contain("frame-ancestors 'self'").And.Contain("report-to csp").And.NotContain("report-uri");
            PanelContentSecurityPolicy.ReportingEndpoints(PathString.Empty).Should().Be("csp=\"/csp-report\"");
            PanelContentSecurityPolicy.ReportingEndpoints("/mail").Should().Be("csp=\"/mail/csp-report\"");
            p.Should().NotContain("'unsafe-eval'");
            p.Should().NotContain("script-src 'self' 'unsafe-inline'");
            p.Should().NotContain("*");
            p.Should().NotContain("unsafe-inline", "messages are shown in a page with its own policy").And.NotContain("http:").And.NotContain("https:");
        }

        [Theory]
        [InlineData("/preview-frame.html", "", PreviewFramePolicy.Sanitised)]
        [InlineData("/base/preview-frame.html", "?remote=1", PreviewFramePolicy.Original)]
        [InlineData("/preview-frame.html", "?remote=yes", PreviewFramePolicy.Sanitised)]
        [InlineData("/index.html", "?remote=1", null)]
        public void PreviewHostPage_HasItsOwnPolicy(string path, string query, string policy)
        {
            var context = new DefaultHttpContext();
            context.Request.Path = path;
            context.Request.QueryString = new QueryString(query);
            PreviewFramePolicy.Apply(context);
            context.Response.Headers.ContentSecurityPolicy.ToString().Should().Be(policy ?? string.Empty);
            PreviewFramePolicy.Sanitised.Should().Contain("script-src 'none'").And.NotContain("http");
            PreviewFramePolicy.Original.Should().Contain("script-src 'none'").And.Contain("default-src 'none'");
        }

        [Fact]
        public void ApiDocumentationPage_HasNoInlineScriptOrStyle()
        {
            string html = ApiDocumentationPage.Html("A <b>");
            html.Should().Contain("A &lt;b&gt;").And.Contain("../api-docs.js").And.NotContain("<style").And.NotContain("style=");
            System.Text.RegularExpressions.Regex.Matches(html, "<script(?![^>]*src=)").Should().BeEmpty();
        }

        [Fact]
        public void Header_IsAdded_ButNotOverMessageContentPolicy()
        {
            var plain = new DefaultHttpContext();
            PanelContentSecurityPolicy.AddUnlessContentPolicy(plain.Response, PanelContentSecurityPolicy.HeaderFor("ReportOnly"));
            plain.Response.Headers["Content-Security-Policy-Report-Only"].ToString().Should().Be(PanelContentSecurityPolicy.Policy);

            var content = new DefaultHttpContext();
            ContentSecurityHeaders.ApplyUntrustedContentPolicy(content.Response);
            PanelContentSecurityPolicy.AddUnlessContentPolicy(content.Response, PanelContentSecurityPolicy.HeaderFor("ReportOnly"));
            content.Response.Headers.ContainsKey("Content-Security-Policy-Report-Only").Should().BeFalse();
            content.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("sandbox");
        }

        [Fact]
        public void Report_BecomesOneSanitizedLine_AndDuplicatesAreDropped()
        {
            var log = new CspViolationLog();
            string body = "{\"csp-report\":{\"document-uri\":\"https://h/login?token=SECRET\",\"effective-directive\":\"script-src-elem\",\"blocked-uri\":\"inline\",\"source-file\":\"https://h/a.js?x=1\\r\\nFORGED\"}}";

            string line = log.Format(body);

            line.Should().Contain("directive=script-src-elem").And.Contain("blocked=inline").And.Contain("document=https://h/login");
            line.Should().NotContain("SECRET").And.NotContain("\r").And.NotContain("\n");
            log.Format(body).Should().BeNull("the same violation is logged once");
        }

        [Fact]
        public void Report_ModernFormat_IsUnderstood_AndGarbageIsIgnored()
        {
            var log = new CspViolationLog();
            log.Format("[{\"type\":\"csp-violation\",\"body\":{\"effectiveDirective\":\"img-src\",\"blockedURL\":\"https://evil.example/x.png\",\"documentURL\":\"https://h/\"}}]")
                .Should().Contain("directive=img-src");
            log.Format("{\"type\":\"csp-violation\",\"url\":\"https://h/\",\"body\":{\"effectiveDirective\":\"style-src-elem\",\"blockedURL\":\"inline\",\"documentURL\":\"https://h/\"}}")
                .Should().Contain("directive=style-src-elem", "Safari sends one report without the list");
            log.Format("not json").Should().BeNull();
            log.Format("[1]").Should().BeNull();
            log.Format("5").Should().BeNull();
            log.Format("{}").Should().BeNull();
            log.Format("").Should().BeNull();
            log.Format(new string('a', CspViolationLog.MaxBodyBytes + 1)).Should().BeNull();
        }

        [Fact]
        public void Report_FloodOfDistinctViolations_IsCapped()
        {
            var log = new CspViolationLog();
            int logged = 0;
            for (int i = 0; i < 1000; i++)
            {
                if (log.Format("{\"csp-report\":{\"effective-directive\":\"img-src\",\"blocked-uri\":\"https://e/" + i + "\"}}") != null)
                {
                    logged++;
                }
            }

            logged.Should().BeLessThanOrEqualTo(200);
        }
    }
}
