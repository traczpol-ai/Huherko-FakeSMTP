using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Huherko.FakeSmtp.Server.Html;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (finding SA-001, SA-002): no stack traces outside Development, anti-clickjacking headers.</summary>
    public class BaselineResponsePolicyTests
    {
        [Fact]
        public void BaselineHeaders_BlockForeignFraming_AndDisableReferrer()
        {
            var context = new DefaultHttpContext();

            BaselineResponsePolicy.ApplyBaselineHeaders(context.Response);

            context.Response.Headers["X-Frame-Options"].ToString().Should().Be("SAMEORIGIN");
            context.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
            context.Response.Headers["Permissions-Policy"].ToString().Should().Contain("camera=()");
        }

        [Theory]
        [InlineData("https", "smtp.example.test", true)]
        [InlineData("http", "localhost", true)]
        [InlineData("http", "127.0.0.1", true)]
        [InlineData("http", "[::1]", true)]
        [InlineData("http", "smtp.example.test", false)]
        public void CrossOriginHeaders_AreSentWhereBrowsersUseThem(string scheme, string host, bool opener)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = scheme;
            context.Request.Host = new HostString(host);

            BaselineResponsePolicy.ApplyCrossOriginHeaders(context);

            context.Response.Headers["Cross-Origin-Opener-Policy"].ToString().Should().Be(opener ? "same-origin" : "");
            context.Response.Headers["Cross-Origin-Resource-Policy"].ToString().Should().Be("same-origin");
        }

        [Fact]
        public void OnlyTheMalformedFormKey_IsLeftOutOfTheErrorLog()
        {
            BaselineResponsePolicy.IsMalformedFormKey(new ArgumentException("The key '[' is invalid JQuery syntax because it is missing a closing bracket.")).Should().BeTrue();
            BaselineResponsePolicy.IsMalformedFormKey(new ArgumentException("other")).Should().BeFalse();
            BaselineResponsePolicy.IsMalformedFormKey(new InvalidOperationException("invalid JQuery syntax")).Should().BeFalse();
            BaselineResponsePolicy.IsMalformedFormKey(null).Should().BeFalse();
        }

        [Fact]
        public void Hsts_IsSentOnlyOnHttps_WithConfiguredMaxAge_AndNoPreload()
        {
            var https = new DefaultHttpContext();
            https.Request.Scheme = "https";
            BaselineResponsePolicy.ApplyHsts(https, 15552000);
            https.Response.Headers["Strict-Transport-Security"].ToString().Should().Be("max-age=15552000");

            var http = new DefaultHttpContext();
            http.Request.Scheme = "http";
            BaselineResponsePolicy.ApplyHsts(http, 15552000);
            http.Response.Headers.ContainsKey("Strict-Transport-Security").Should().BeFalse("HSTS over plain HTTP is ignored by browsers and misleading");

            var off = new DefaultHttpContext();
            off.Request.Scheme = "https";
            BaselineResponsePolicy.ApplyHsts(off, 0);
            off.Response.Headers.ContainsKey("Strict-Transport-Security").Should().BeFalse("0 switches the header off");
        }

        [Fact]
        public async Task MalformedFormFieldName_Gives400_R4_002()
        {
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();
            context.Features.Set<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>(new Microsoft.AspNetCore.Diagnostics.ExceptionHandlerFeature
            {
                Error = new ArgumentException("The key '[' is invalid JQuery syntax because it is missing a closing bracket. (Parameter 'key')"),
            });

            await BaselineResponsePolicy.WriteGenericErrorAsync(context);

            context.Response.StatusCode.Should().Be(400);
            context.Response.Body.Position = 0;
            new StreamReader(context.Response.Body, Encoding.UTF8).ReadToEnd().Should().Be(BaselineResponsePolicy.BadRequestBody);
        }

        [Fact]
        public async Task GenericError_ContainsNoExceptionDetails()
        {
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();

            await BaselineResponsePolicy.WriteGenericErrorAsync(context);

            context.Response.StatusCode.Should().Be(500);
            context.Response.ContentType.Should().Be("application/problem+json");
            context.Response.Body.Position = 0;
            string body = new StreamReader(context.Response.Body, Encoding.UTF8).ReadToEnd();
            body.Should().Be(BaselineResponsePolicy.GenericErrorBody);
            body.Should().NotContain("Exception").And.NotContain("at ").And.NotContain("\\");
        }

        [Fact]
        public void Startup_UsesDeveloperExceptionPage_OnlyInDevelopment()
        {
            string startup = File.ReadAllText(FindRepoFile("Huherko.FakeSmtp/Startup.cs"));
            int call = startup.IndexOf("UseDeveloperExceptionPage()", System.StringComparison.Ordinal);
            call.Should().BeGreaterThan(0);
            string before = startup.Substring(System.Math.Max(0, call - 120), System.Math.Min(120, call));
            before.Should().Contain("env.IsDevelopment()", "the developer exception page leaks stack traces, paths and cookies");
            startup.Should().Contain("UseExceptionHandler(");
            startup.Should().NotContain("WriteAsync(ex.Message)", "the exception message of a missing file contains a server path");
        }

        private static string FindRepoFile(string relative)
        {
            string dir = System.AppContext.BaseDirectory;
            while (dir != null)
            {
                string candidate = Path.Combine(dir, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = Path.GetDirectoryName(dir);
            }

            throw new FileNotFoundException(relative);
        }
    }
}
