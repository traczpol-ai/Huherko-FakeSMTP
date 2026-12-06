using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>
    /// Etap 10b (ADR-028): API przy wyłączonym zewnętrznym relay. Administrator dostaje 409 z czytelnym komunikatem
    /// (zamiast cichego 200 albo 500), GET /api/server pokazuje stan relay i limit rozmiaru wiadomości.
    /// Dostęp User → 403 jest sprawdzany mapą polityk w <c>WebAuthorizationTests</c> i w E2E.
    /// </summary>
    public class ExternalRelayApiTests : IDisposable
    {
        private static readonly Guid MessageId = new("5b0f2f7c-6f0c-4c8e-9a43-1f1f0a0b10b1");
        private readonly FakeSmtpDbContext context;
        private readonly IFakeSmtpServer server = Substitute.For<IFakeSmtpServer>();
        private readonly MessagesController controller;

        public ExternalRelayApiTests()
        {
            context = new FakeSmtpDbContext(new SqliteInMemory().ContextOptions);
            context.Messages.Add(new DbModel.Message
            {
                Id = MessageId,
                From = "sender@example.com",
                To = "to@example.com",
                Data = System.Text.Encoding.ASCII.GetBytes("From: sender@example.com\r\nTo: to@example.com\r\nSubject: s\r\n\r\nbody\r\n"),
            });
            context.SaveChanges();

            var repository = Substitute.For<IMessagesRepository>();
            repository.DbContext.Returns(context);
            repository.TryGetMessageInScope(Arg.Any<Guid>(), Arg.Any<Huherko.FakeSmtp.Server.Acl.AccessPrincipal>(), Arg.Any<bool>())
                .ReturnsForAnyArgs(call => context.Messages.SingleOrDefaultAsync(m => m.Id == call.Arg<Guid>()));

            controller = new MessagesController(repository, server, new MimeProcessingService(), TestAccess.Administrator)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
            controller.ControllerContext.HttpContext.Request.ContentType = "multipart/form-data";
            controller.ProblemDetailsFactory = new TestProblemDetailsFactory();
        }

        private static void ShouldBeDisabledConflict(IActionResult result)
        {
            var objectResult = result.Should().BeAssignableTo<ObjectResult>().Which;
            objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
            var problem = objectResult.Value.Should().BeOfType<ProblemDetails>().Which;
            problem.Title.Should().Be("External relay and delivery are disabled");
            problem.Detail.Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
        }

        [Fact]
        public async Task Relay_WhenBlocked_Returns409_AndRecordsNoRelay()
        {
            server.TryRelayMessage(Arg.Any<DbModel.Message>(), Arg.Any<MailboxAddress[]>(), Arg.Any<Huherko.FakeSmtp.Server.Relay.RelayMode>())
                .Returns(new RelayResult { WasBlocked = true, BlockedReason = ExternalDeliveryDisabledException.DisabledMessage });

            var result = await controller.RelayMessage(MessageId, new MessageRelayOptions { OverrideRecipientAddresses = new[] { "x@external.test" } });

            ShouldBeDisabledConflict(result);
            context.MessageRelays.Should().BeEmpty();
        }

        [Fact]
        public async Task Send_WhenDisabled_Returns409()
        {
            server.When(s => s.Send(Arg.Any<IDictionary<string, string>>(), Arg.Any<string[]>(), Arg.Any<string[]>(), Arg.Any<string>(),
                    Arg.Any<string[]>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<AttachmentInfo>>()))
                .Do(_ => throw new ExternalDeliveryDisabledException(ExternalDeliveryDisabledException.DisabledMessage));

            ShouldBeDisabledConflict(await controller.Send("to@external.test", null, null, "from@example.com", false, "subject", "<p>x</p>"));
            ShouldBeDisabledConflict(await controller.Reply(MessageId, "to@external.test", null, null, "from@example.com", false, "Re: s", "<p>x</p>"));
        }

        [Fact]
        public async Task Send_WhenAllowed_ReturnsOk()
        {
            (await controller.Send("to@external.test", null, null, "from@example.com", false, "subject", "<p>x</p>"))
                .Should().BeOfType<OkResult>();
        }

        private static ServerController CreateServerController(RelayOptions relay, ServerOptions serverOptions, string role)
        {
            var hosting = Substitute.For<IHostingEnvironmentHelper>();
            hosting.SettingsAreEditable.Returns(false);
            var serverController = new ServerController(Substitute.For<IFakeSmtpServer>(), imapServer: null, pop3Server: null,
                new TestOptionsMonitor<ServerOptions>(serverOptions), new TestOptionsMonitor<RelayOptions>(relay),
                new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()), commandLineOptions: null, new CommandLineOptions(), hosting);
            var user = new AppUser
            {
                UserName = "web-" + role.ToLowerInvariant(),
                NormalizedUserName = "WEB-" + role.ToUpperInvariant(),
                RoleId = role == Role.AdministratorName ? Role.AdministratorId : Role.UserId,
            };
            serverController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AppAuth.CreatePrincipal(user) } };
            return serverController;
        }

        [Theory]
        [InlineData(false, "", false)]
        [InlineData(false, "relay.example.test", false)]
        [InlineData(true, "", false)]
        [InlineData(true, "relay.example.test", true)]
        public void GetServer_ShowsRelayState(bool enabled, string smtpServer, bool allowed)
        {
            var result = CreateServerController(new RelayOptions { Enabled = enabled, SmtpServer = smtpServer },
                new ServerOptions { MaxMessageSize = 50L * 1024 * 1024 }, Role.AdministratorName).GetServer();

            result.RelayEnabled.Should().Be(enabled);
            result.RelayExternalDeliveryAllowed.Should().Be(allowed);
            result.MaxMessageSize.Should().Be(50L * 1024 * 1024);
        }

        [Fact]
        public void GetServer_ForUser_HidesRelayConfiguration()
        {
            var result = CreateServerController(new RelayOptions { Enabled = true, SmtpServer = "relay.example.test", AutomaticEmails = new[] { "a@b.test" } },
                new ServerOptions(), Role.UserName).GetServer();

            result.RelaySmtpServer.Should().BeNull();
            result.RelayAutomaticEmails.Should().BeEmpty();
            result.SettingsAreEditable.Should().BeFalse();
        }

        public void Dispose() => context.Dispose();

        /// <summary>Minimalna fabryka ProblemDetails dla kontrolera poza hostem ASP.NET Core.</summary>
        internal sealed class TestProblemDetailsFactory : Microsoft.AspNetCore.Mvc.Infrastructure.ProblemDetailsFactory
        {
            public override ProblemDetails CreateProblemDetails(HttpContext httpContext, int? statusCode = null, string title = null,
                string type = null, string detail = null, string instance = null) =>
                new() { Status = statusCode, Title = title, Type = type, Detail = detail, Instance = instance };

            public override ValidationProblemDetails CreateValidationProblemDetails(HttpContext httpContext,
                Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary modelStateDictionary, int? statusCode = null, string title = null,
                string type = null, string detail = null, string instance = null) =>
                new(modelStateDictionary) { Status = statusCode, Title = title, Detail = detail };
        }
    }
}
