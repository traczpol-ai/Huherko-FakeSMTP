using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Sending;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.Relay;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Sending
{
    /// <summary>
    /// ADR-049: własne nagłówki w POST /api/messages/send i wysyłka surowego EML (POST /api/messages/send/raw).
    /// Obie drogi przechodzą przez te same bramki relay co Compose (ADR-028, ADR-048): bez zgody, bez reguł albo bez
    /// reguły FORWARD nic nie wychodzi. Przy surowym EML każdy nadawca (koperta, From, Sender) musi przejść reguły.
    /// </summary>
    public class RawSendAndCustomHeadersTests
    {
        // ---------- OutgoingHeaderPolicy ----------

        [Fact]
        public void HeaderPolicy_AcceptsCustomHeaders()
        {
            var errors = OutgoingHeaderPolicy.TryParse(new[] { "X-Test-Run: 42", "Reply-To: support@example.com", "List-Unsubscribe: <mailto:u@example.com>" }, out var headers);

            errors.Should().BeEmpty();
            headers.Select(h => (h.Name, h.Value)).Should().Equal(("X-Test-Run", "42"), ("Reply-To", "support@example.com"), ("List-Unsubscribe", "<mailto:u@example.com>"));
        }

        [Theory]
        [InlineData("From: ceo@bank.test")]
        [InlineData("from: ceo@bank.test")]
        [InlineData("Sender: ceo@bank.test")]
        [InlineData("Bcc: hidden@example.com")]
        [InlineData("Content-Type: text/plain")]
        [InlineData("content-transfer-encoding: base64")]
        [InlineData("Received: from trusted.partner.test (trusted.partner.test [192.0.2.1])")]
        [InlineData("Message-ID: <x@y>")]
        [InlineData("Subject: other")]
        public void HeaderPolicy_RejectsReservedHeaders(string header)
        {
            OutgoingHeaderPolicy.TryParse(new[] { header }, out var headers).Should().ContainSingle().Which.Should().Contain("cannot be overridden");
            headers.Should().BeEmpty();
        }

        [Theory]
        [InlineData("NoColon")]
        [InlineData(": value")]
        [InlineData("Bad Name: value")]
        [InlineData("X-Inject: a\r\nBcc: victim@example.com")]
        [InlineData("X-Nul: a\0b")]
        public void HeaderPolicy_RejectsMalformedHeaders_AndHeaderInjection(string header)
        {
            OutgoingHeaderPolicy.TryParse(new[] { header }, out _).Should().NotBeEmpty();
        }

        [Fact]
        public void HeaderPolicy_LimitsCountAndLength()
        {
            OutgoingHeaderPolicy.TryParse(Enumerable.Range(0, OutgoingHeaderPolicy.MaxHeaders + 1).Select(i => $"X-H{i}: v"), out _).Should().NotBeEmpty();
            OutgoingHeaderPolicy.TryParse(new[] { "X-Long: " + new string('a', OutgoingHeaderPolicy.MaxValueLength + 1) }, out _).Should().NotBeEmpty();
            OutgoingHeaderPolicy.TryParse(new[] { new string('X', OutgoingHeaderPolicy.MaxNameLength + 1) + ": v" }, out _).Should().NotBeEmpty();
        }

        // ---------- FakeSmtpServer.SendRaw ----------

        private static RelayRuleSnapshot Rule(long id, RelayRuleAction action, RelayRuleScope scope, params (RelayRuleConditionType Type, string Value)[] conditions) => new()
        {
            Id = id,
            Name = "rule " + id,
            Action = action,
            Scope = scope,
            Conditions = conditions.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(c => c.Value).ToList()),
        };

        private static RelayRuleSnapshot AllowSenderDomain(string domain) =>
            Rule(1, RelayRuleAction.FORWARD, RelayRuleScope.MANUAL, (RelayRuleConditionType.SENDER_DOMAIN, domain));

        private sealed class Harness : IDisposable
        {
            public FakeSmtpRelayServer Relay { get; } = new();
            public int FactoryCalls;
            public FakeSmtpServer Server;

            public void Dispose() => Relay.Dispose();
        }

        private static Harness CreateServer(bool enabled, params RelayRuleSnapshot[] rules)
        {
            var harness = new Harness();
            var relayMonitor = new TestOptionsMonitor<RelayOptions>(new RelayOptions { Enabled = enabled, SmtpServer = "127.0.0.1", SmtpPort = harness.Relay.Port });
            var serverMonitor = new TestOptionsMonitor<ServerOptions>(new ServerOptions());
            harness.Server = new FakeSmtpServer(
                Substitute.For<IServiceScopeFactory>(),
                serverMonitor,
                relayMonitor,
                Substitute.For<INotificationsSender>(),
                o =>
                {
                    harness.FactoryCalls++;
                    var client = new SmtpClient { Timeout = 15000 };
                    client.Connect(o.SmtpServer, o.SmtpPort, SecureSocketOptions.None);
                    return client;
                },
                Substitute.For<ITaskQueue>(),
                new ScriptingHost(relayMonitor, serverMonitor),
                relayRuleProvider: new StaticRelayRuleProvider(rules.Select(r => new RelayRuleSnapshot
                {
                    Id = r.Id, Name = r.Name, Action = r.Action, Scope = r.Scope, RedirectTo = r.RedirectTo, Expression = r.Expression, Conditions = r.Conditions,
                    Target = new RelayTargetServer("127.0.0.1", harness.Relay.Port, SecureSocketOptions.None),
                }).ToArray()));
            return harness;
        }

        private static MimeMessage RawMessage(string from = "qa@allowed.test", string sender = null)
        {
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(from));
            if (sender != null)
            {
                message.Sender = MailboxAddress.Parse(sender);
            }

            message.To.Add(MailboxAddress.Parse("to@external.test"));
            message.Bcc.Add(MailboxAddress.Parse("hidden@external.test"));
            message.Subject = "raw test";
            message.Headers.Add("X-Custom-Raw", "kept as is");
            message.Body = new TextPart("plain") { Text = "raw body" };
            return message;
        }

        [Fact]
        public void SendRaw_WhenRelayDisabled_IsBlocked_WithoutConnecting()
        {
            using var harness = CreateServer(false, AllowSenderDomain("allowed.test"));

            Action send = () => harness.Server.SendRaw(RawMessage(), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage(ExternalDeliveryDisabledException.DisabledMessage);
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void SendRaw_WithoutRules_IsBlocked()
        {
            using var harness = CreateServer(true);

            Action send = () => harness.Server.SendRaw(RawMessage(), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage(ExternalDeliveryDisabledException.NoRulesMessage);
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void SendRaw_HeaderFromNotAllowedByRules_IsBlocked_EvenIfEnvelopeSenderIsAllowed()
        {
            using var harness = CreateServer(true, AllowSenderDomain("allowed.test"));

            Action send = () => harness.Server.SendRaw(RawMessage(from: "ceo@bank.test"), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage("Relay rules do not allow*to@external.test*");
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void SendRaw_SenderHeaderNotAllowedByRules_IsBlocked()
        {
            using var harness = CreateServer(true, AllowSenderDomain("allowed.test"));

            Action send = () => harness.Server.SendRaw(RawMessage(sender: "relay@other.test"), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>();
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void SendRaw_BlockRuleForHeaderSender_Wins()
        {
            using var harness = CreateServer(true,
                Rule(1, RelayRuleAction.BLOCK, RelayRuleScope.BOTH, (RelayRuleConditionType.SENDER_EMAIL, "ceo@allowed.test")),
                Rule(2, RelayRuleAction.FORWARD, RelayRuleScope.MANUAL, (RelayRuleConditionType.SENDER_DOMAIN, "allowed.test")));

            Action send = () => harness.Server.SendRaw(RawMessage(from: "ceo@allowed.test"), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>();
        }

        [Fact]
        public void SendRaw_ReceivedHeadersInEml_DoNotSatisfyIntermediateServerRules()
        {
            // Nagłówki Received w surowym EML podaje wysyłający, więc nie mogą otworzyć relay regułą „serwer pośredni”.
            using var harness = CreateServer(true,
                Rule(1, RelayRuleAction.FORWARD, RelayRuleScope.MANUAL, (RelayRuleConditionType.RELAY_HOST, "trusted.partner.test")));
            var message = RawMessage();
            message.Headers.Add("Received", "from trusted.partner.test (trusted.partner.test [192.0.2.1]) by mx.test; Mon, 1 Dec 2026 10:00:00 +0000");

            Action send = () => harness.Server.SendRaw(message, "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>();
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void SendRaw_ManualScopeOnly_AutomaticRuleDoesNotAllow()
        {
            using var harness = CreateServer(true,
                Rule(1, RelayRuleAction.FORWARD, RelayRuleScope.AUTOMATIC, (RelayRuleConditionType.SENDER_DOMAIN, "allowed.test")));

            Action send = () => harness.Server.SendRaw(RawMessage(), "qa@allowed.test", new[] { "to@external.test" });

            send.Should().Throw<ExternalDeliveryDisabledException>();
        }

        [Fact]
        public void SendRaw_WhenAllowed_SendsMessageUnchanged_WithEnvelope_AndWithoutBccHeader()
        {
            using var harness = CreateServer(true, AllowSenderDomain("allowed.test"));

            harness.Server.SendRaw(RawMessage(), "bounce@allowed.test", new[] { "to@external.test", "hidden@external.test" });

            harness.FactoryCalls.Should().Be(1);
            harness.Relay.MailFrom.Should().Equal("bounce@allowed.test");
            harness.Relay.Recipients.Should().BeEquivalentTo("to@external.test", "hidden@external.test");
            string data = harness.Relay.Messages.Should().ContainSingle().Which;
            data.Should().Contain("X-Custom-Raw: kept as is");
            data.Should().Contain("Subject: raw test");
            data.Should().Contain("raw body");
            data.Should().Contain("Message-Id:", "brakujący Message-ID uzupełnia serwer");
            data.Should().NotContain("hidden@external.test", "MailKit nie wysyła nagłówka Bcc");
        }

        // ---------- Kontroler ----------

        private static MessagesController Controller(IFakeSmtpServer server, string contentType, byte[] body = null)
        {
            var http = new DefaultHttpContext();
            http.Request.ContentType = contentType;
            http.Request.Body = new MemoryStream(body ?? Array.Empty<byte>());
            return new MessagesController(Substitute.For<IMessagesRepository>(), server, new MimeProcessingService(), TestAccess.Administrator)
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                ProblemDetailsFactory = new ExternalRelayApiTests.TestProblemDetailsFactory(),
            };
        }

        [Fact]
        public async Task Send_WithCustomHeaders_PassesThemToServer()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "multipart/form-data");

            var result = await controller.Send("to@external.test", null, null, "from@example.com", false, "subject", "<p>x</p>",
                header: new[] { "X-Test-Run: 42", "Reply-To: support@example.com" });

            result.Should().BeOfType<OkResult>();
            server.Received(1).Send(
                Arg.Is<IDictionary<string, string>>(h => h["X-Test-Run"] == "42" && h["reply-to"] == "support@example.com" && h.Count == 2),
                Arg.Any<string[]>(), Arg.Any<string[]>(), "from@example.com", Arg.Any<string[]>(), "subject", "<p>x</p>", Arg.Any<IEnumerable<AttachmentInfo>>());
        }

        [Fact]
        public async Task Send_WithReservedHeader_Returns400_AndSendsNothing()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "multipart/form-data");

            var result = await controller.Send("to@external.test", null, null, "from@example.com", false, "subject", "<p>x</p>",
                header: new[] { "From: ceo@bank.test" });

            var objectResult = result.Should().BeAssignableTo<ObjectResult>().Which;
            objectResult.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            objectResult.Value.Should().BeOfType<ValidationProblemDetails>().Which.Errors["header"].Should().ContainSingle();
            server.DidNotReceiveWithAnyArgs().Send(default, default, default, default, default, default, default, default);
        }

        private static byte[] Eml(string text) => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n"));

        [Fact]
        public async Task SendRaw_DefaultsEnvelopeFromHeaders()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "message/rfc822",
                Eml("From: QA <qa@allowed.test>\nTo: a@external.test, b@external.test\nCc: c@external.test\nBcc: d@external.test\nSubject: s\n\nbody\n"));

            (await controller.SendRaw()).Should().BeOfType<OkResult>();

            server.Received(1).SendRaw(Arg.Is<MimeMessage>(m => m.Subject == "s"), "qa@allowed.test",
                Arg.Is<string[]>(r => r.SequenceEqual(new[] { "a@external.test", "b@external.test", "c@external.test", "d@external.test" })));
        }

        [Fact]
        public async Task SendRaw_ExplicitEnvelope_OverridesHeaders()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "message/rfc822", Eml("From: qa@allowed.test\nTo: a@external.test\nSubject: s\n\nbody\n"));

            (await controller.SendRaw(from: "Bounce <bounce@allowed.test>", to: "x@external.test, y@external.test")).Should().BeOfType<OkResult>();

            server.Received(1).SendRaw(Arg.Any<MimeMessage>(), "bounce@allowed.test",
                Arg.Is<string[]>(r => r.SequenceEqual(new[] { "x@external.test", "y@external.test" })));
        }

        [Theory]
        [InlineData("")]
        [InlineData("Subject: no sender and no recipients\n\nbody\n")]
        [InlineData("From: qa@allowed.test\nSubject: no recipients\n\nbody\n")]
        public async Task SendRaw_InvalidInput_Returns400(string eml)
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "message/rfc822", Eml(eml));

            var result = await controller.SendRaw();

            result.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            server.DidNotReceiveWithAnyArgs().SendRaw(default, default, default);
        }

        [Fact]
        public async Task SendRaw_InvalidRecipient_Returns400()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var controller = Controller(server, "message/rfc822", Eml("From: qa@allowed.test\nTo: a@external.test\nSubject: s\n\nbody\n"));

            var result = await controller.SendRaw(to: "not an address");

            result.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        }

        [Fact]
        public async Task SendRaw_BlockedByRules_Returns409()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            server.When(s => s.SendRaw(Arg.Any<MimeMessage>(), Arg.Any<string>(), Arg.Any<string[]>()))
                .Do(_ => throw new ExternalDeliveryDisabledException(ExternalDeliveryDisabledException.NotAllowedByRules(new[] { "a@external.test" })));
            var controller = Controller(server, "message/rfc822", Eml("From: qa@allowed.test\nTo: a@external.test\nSubject: s\n\nbody\n"));

            var result = await controller.SendRaw();

            var objectResult = result.Should().BeAssignableTo<ObjectResult>().Which;
            objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
            objectResult.Value.Should().BeOfType<ProblemDetails>().Which.Title.Should().Be("Blocked by relay rules");
        }
    }
}
