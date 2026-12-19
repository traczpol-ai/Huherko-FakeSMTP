using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests
{
    /// <summary>Stage 10 (observability): GET /api/health is ok, degraded (no SMTP listener) or unavailable (database unreachable, 503).</summary>
    public sealed class HealthControllerTests : IDisposable
    {
        private readonly SqliteInMemory sqlite = new();

        private static IFakeSmtpServer Smtp(bool running)
        {
            IFakeSmtpServer s = Substitute.For<IFakeSmtpServer>();
            s.IsRunning.Returns(running);
            return s;
        }

        [Fact]
        public async Task DatabaseUpAndSmtpRunning_IsOk()
        {
            using var context = new FakeSmtpDbContext(sqlite.ContextOptions);
            ActionResult<HealthController.HealthStatus> result = await new HealthController(context, Smtp(true)).Get(CancellationToken.None);

            result.Value.Status.Should().Be("ok");
            result.Value.Smtp.Should().Be("running");
        }

        [Fact]
        public async Task SmtpStopped_IsDegradedButStill200()
        {
            using var context = new FakeSmtpDbContext(sqlite.ContextOptions);
            ActionResult<HealthController.HealthStatus> result = await new HealthController(context, Smtp(false)).Get(CancellationToken.None);

            result.Result.Should().BeNull("degraded is a normal 200 body, so a container is not restarted because an administrator stopped SMTP");
            result.Value.Status.Should().Be("degraded");
            result.Value.Smtp.Should().Be("stopped");
        }

        [Fact]
        public async Task DatabaseUnreachable_Is503Unavailable()
        {
            var context = new FakeSmtpDbContext(sqlite.ContextOptions);
            context.Dispose();                                     // a disposed context cannot reach the database

            ActionResult<HealthController.HealthStatus> result = await new HealthController(context, Smtp(true)).Get(CancellationToken.None);

            ObjectResult objectResult = result.Result.Should().BeOfType<ObjectResult>().Subject;
            objectResult.StatusCode.Should().Be(503);
            ((HealthController.HealthStatus)objectResult.Value).Status.Should().Be("unavailable");
        }

        public void Dispose() => sqlite.Dispose();
    }
}
