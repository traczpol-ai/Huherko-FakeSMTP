using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Strona /setup: dostęp lokalny vs zdalny, jednorazowy token, trwałe zamknięcie (ADR-004).</summary>
    public class SetupControllerTests : IDisposable
    {
        private const string Password = AdminBootstrapServiceTests.GoodPassword;
        private static readonly IPAddress RemoteIp = IPAddress.Parse("192.0.2.10");

        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly string tokenDir = Path.Combine(Path.GetTempPath(), "fakesmtp-setup-" + Guid.NewGuid().ToString("N"));
        private readonly BootstrapTokenStore tokenStore;
        private readonly IAntiforgery antiforgery = Substitute.For<IAntiforgery>();

        public SetupControllerTests()
        {
            tokenStore = new BootstrapTokenStore(Path.Combine(tokenDir, BootstrapTokenStore.DefaultFileName));
            antiforgery.GetAndStoreTokens(Arg.Any<HttpContext>())
                .Returns(new AntiforgeryTokenSet("req-token", "cookie-token", "__RequestVerificationToken", null));
            antiforgery.IsRequestValidAsync(Arg.Any<HttpContext>()).Returns(true);
        }

        public void Dispose()
        {
            db.Dispose();
            if (Directory.Exists(tokenDir))
            {
                Directory.Delete(tokenDir, true);
            }
        }

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private SetupController NewController(FakeSmtpDbContext context, IPAddress remoteIp, string host = "localhost",
            string forwardedFor = null)
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Connection.RemoteIpAddress = remoteIp;
            httpContext.Request.Host = new HostString(host, 5000);
            if (forwardedFor != null)
            {
                httpContext.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }

            var service = new AdminBootstrapService(context, new AppPasswordHasher(), new PasswordPolicy(), tokenStore);
            return new SetupController(service, tokenStore, antiforgery)
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext },
            };
        }

        private async Task<int> AdminCount()
        {
            await using var context = NewContext();
            return await context.AppUsers.CountAsync();
        }

        private static int Status(IActionResult result) => result switch
        {
            ContentResult c => c.StatusCode ?? 200,
            StatusCodeResult s => s.StatusCode,
            _ => throw new InvalidOperationException(result.GetType().Name),
        };

        [Fact]
        public async Task Get_FromLoopback_ShowsFormWithoutTokenField_AndSecurityHeaders()
        {
            await using var context = NewContext();
            var controller = NewController(context, IPAddress.Loopback);

            var result = (ContentResult)await controller.Get();

            result.StatusCode.Should().Be(200);
            result.Content.Should().Contain("Administrator Login").And.Contain("Confirm Password").And.Contain("req-token");
            result.Content.Should().Contain("<title>Huherko FakeSMTP - setup</title>").And.Contain("Based on smtp4dev (BSD 3-Clause license");
            result.Content.Should().NotContain("name=\"token\"");
            controller.Response.Headers.CacheControl.ToString().Should().Be("no-cache, no-store");
            controller.Response.Headers.ContentSecurityPolicy.ToString().Should().Contain("frame-ancestors 'none'");
        }

        [Fact]
        public async Task Get_FromRemote_AsksForToken()
        {
            await using var context = NewContext();
            var result = (ContentResult)await NewController(context, RemoteIp, "smtp.example.test").Get();

            result.Content.Should().Contain("name=\"token\"");
        }

        [Fact]
        public async Task Post_FromLoopback_CreatesAdministrator()
        {
            await using var context = NewContext();

            var result = await NewController(context, IPAddress.IPv6Loopback, "[::1]").Post("admin", Password, Password, null);

            Status(result).Should().Be(200);
            (await AdminCount()).Should().Be(1);
        }

        [Fact]
        public async Task Post_FromRemoteWithoutToken_IsForbidden()
        {
            tokenStore.Generate();
            await using var context = NewContext();

            var result = await NewController(context, RemoteIp, "smtp.example.test").Post("admin", Password, Password, null);

            Status(result).Should().Be(403);
            (await AdminCount()).Should().Be(0);
        }

        [Fact]
        public async Task Post_FromRemoteWithWrongToken_IsForbidden()
        {
            tokenStore.Generate();
            await using var context = NewContext();

            var result = await NewController(context, RemoteIp, "smtp.example.test").Post("admin", Password, Password, "zly-token");

            Status(result).Should().Be(403);
            (await AdminCount()).Should().Be(0);
        }

        [Fact]
        public async Task Post_FromRemoteWithValidToken_CreatesAdministrator_AndTokenCannotBeReused()
        {
            string token = tokenStore.Generate();

            await using (var context = NewContext())
            {
                var first = await NewController(context, RemoteIp, "smtp.example.test").Post("admin", Password, Password, token);
                Status(first).Should().Be(200);
            }

            tokenStore.Validate(token).Should().BeFalse("token jest jednorazowy");

            await using (var context = NewContext())
            {
                var second = await NewController(context, RemoteIp, "smtp.example.test")
                    .Post("admin2", "Inne-Mocne-Haslo-2026", "Inne-Mocne-Haslo-2026", token);
                Status(second).Should().Be(404);
            }

            (await AdminCount()).Should().Be(1);
        }

        [Fact]
        public async Task AfterBootstrap_SetupReturns404_EvenFromLoopback()
        {
            await using var context = NewContext();
            await NewController(context, IPAddress.Loopback).Post("admin", Password, Password, null);

            Status(await NewController(context, IPAddress.Loopback).Get()).Should().Be(404);
            Status(await NewController(context, IPAddress.Loopback).Post("admin2", Password, Password, null)).Should().Be(404);
            (await AdminCount()).Should().Be(1);
        }

        [Fact]
        public async Task Post_LoopbackBehindReverseProxy_IsTreatedAsRemote()
        {
            await using var context = NewContext();

            var result = await NewController(context, IPAddress.Loopback, "localhost", forwardedFor: "203.0.113.7")
                .Post("admin", Password, Password, null);

            Status(result).Should().Be(403);
            (await AdminCount()).Should().Be(0);
        }

        [Fact]
        public async Task Post_LoopbackWithForeignHostHeader_IsTreatedAsRemote_DnsRebinding()
        {
            await using var context = NewContext();

            var result = await NewController(context, IPAddress.Loopback, "attacker.example").Post("admin", Password, Password, null);

            Status(result).Should().Be(403);
            (await AdminCount()).Should().Be(0);
        }

        [Fact]
        public async Task Post_WithInvalidAntiforgeryToken_IsRejected()
        {
            antiforgery.IsRequestValidAsync(Arg.Any<HttpContext>()).Returns(false);
            await using var context = NewContext();

            var result = await NewController(context, IPAddress.Loopback).Post("admin", Password, Password, null);

            Status(result).Should().Be(400);
            (await AdminCount()).Should().Be(0);
        }

        [Fact]
        public async Task Post_WithPolicyViolation_ShowsErrorsWithoutPassword_AndKeepsBootstrapOpen()
        {
            await using var context = NewContext();

            var result = (ContentResult)await NewController(context, IPAddress.Loopback).Post("admin", "password1234", "password1234", null);

            result.StatusCode.Should().Be(400);
            result.Content.Should().NotContain("password1234");
            Status(await NewController(context, IPAddress.Loopback).Get()).Should().Be(200);
        }

        [Theory]
        [InlineData("127.0.0.1", "localhost", true)]
        [InlineData("127.0.0.1", "127.0.0.1", true)]
        [InlineData("::1", "[::1]", true)]
        [InlineData("::ffff:127.0.0.1", "localhost", true)]
        [InlineData("192.0.2.10", "localhost", false)]
        [InlineData("::ffff:192.0.2.10", "localhost", false)]
        [InlineData("127.0.0.1", "smtp.example.test", false)]
        public void IsLocalRequest_Matrix(string remoteIp, string host, bool expected)
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            httpContext.Request.Host = new HostString(host);

            SetupController.IsLocalRequest(httpContext).Should().Be(expected);
        }
    }
}
