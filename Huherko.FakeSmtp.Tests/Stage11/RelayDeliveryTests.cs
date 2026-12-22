using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NSubstitute;
using Xunit;
using TargetServer = Rnwood.SmtpServer.SmtpServer;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11 (S11-011, S11-012): delivery to real (local) target servers and the stored relay password.</summary>
    public sealed class RelayDeliveryTests : IDisposable
    {
        private readonly List<IDisposable> disposables = new();
        private readonly List<SmtpClient> clients = new();

        public void Dispose()
        {
            foreach (IDisposable d in disposables)
            {
                d.Dispose();
            }
        }

        private (TargetServer Server, List<(string From, MimeMessage Message)> Received, RelayTargetServer Target) StartTarget()
        {
            var received = new List<(string, MimeMessage)>();
            var server = new TargetServer(new Rnwood.SmtpServer.ServerOptions(false, false, "target.example.test", 0, false,
                Array.Empty<string>(), Array.Empty<string>(), null, null, SslProtocols.None, null, null, IPAddress.Loopback));
            server.MessageReceivedEventHandler += async (_, e) =>
            {
                using Stream data = await e.Message.GetData();
                MimeMessage message = await MimeMessage.LoadAsync(data);
                lock (received)
                {
                    received.Add((e.Message.From, message));
                }
            };
            server.Start();
            disposables.Add(server);
            return (server, received, new RelayTargetServer("127.0.0.1", server.ListeningEndpoints[0].Port, SecureSocketOptions.None));
        }

        private static RelayRuleSnapshot Rule(long id, string domain, RelayTargetServer target, params string[] redirectTo) => new()
        {
            Id = id, Name = domain, Action = redirectTo.Length > 0 ? RelayRuleAction.REDIRECT : RelayRuleAction.FORWARD, RedirectTo = redirectTo, Scope = RelayRuleScope.BOTH, Target = target,
            Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>> { [RelayRuleConditionType.RECIPIENT_DOMAIN] = new[] { domain } },
        };

        private FakeSmtpServer CreateServer(params RelayRuleSnapshot[] rules)
        {
            var relay = new TestOptionsMonitor<RelayOptions>(new RelayOptions { Enabled = true });
            var options = new TestOptionsMonitor<ServerOptions>(new ServerOptions());
            return new FakeSmtpServer(Substitute.For<IServiceScopeFactory>(), options, relay, Substitute.For<INotificationsSender>(),
                o =>
                {
                    var client = new SmtpClient();
                    client.Connect(o.SmtpServer, o.SmtpPort, o.TlsMode);
                    clients.Add(client);
                    return client;
                },
                Substitute.For<ITaskQueue>(), new ScriptingHost(relay, options), relayRuleProvider: new StaticRelayRuleProvider(rules));
        }

        private static DbModel.Message Stored(string from, string to) => new()
        {
            Id = Guid.NewGuid(), From = from, To = to, Subject = "relay", ReceivedDate = DateTime.UtcNow,
            Data = Encoding.ASCII.GetBytes($"From: sender@example.com\r\nTo: {to}\r\nSubject: relay\r\n\r\nbody\r\n"),
            Session = new DbModel.Session { StartDate = DateTime.UtcNow },
        };

        [Fact]
        public void Compose_ToTwoServers_SendsTheWholeAttachmentToBoth_AndClosesTheConnections()
        {
            var first = StartTarget();
            var second = StartTarget();
            FakeSmtpServer server = CreateServer(Rule(1, "one.example", first.Target), Rule(2, "two.example", second.Target));
            byte[] content = Encoding.ASCII.GetBytes("attachment content");

            server.Send(new Dictionary<string, string>(), new[] { "a@one.example", "b@two.example" }, Array.Empty<string>(), "from@example.com",
                new[] { "a@one.example", "b@two.example" }, "subject", "<p>x</p>",
                new[] { new AttachmentInfo { FileName = "a.txt", ContentType = "text/plain", Content = new MemoryStream(content) } });

            foreach (var target in new[] { first, second })
            {
                var part = (MimePart)target.Received.Single().Message.Attachments.Single();
                using var decoded = new MemoryStream();
                part.Content.DecodeTo(decoded);
                decoded.ToArray().Should().Equal(content);
            }

            clients.Should().HaveCount(2).And.OnlyContain(c => !c.IsConnected);
        }

        /// <summary>S11-026: the sender address of the rule worked only for automatic relay.</summary>
        [Fact]
        public void ComposeAndRawSend_UseTheSenderAddressOfTheRule()
        {
            var first = StartTarget();
            var second = StartTarget();
            FakeSmtpServer server = CreateServer(Rule(1, "one.example", first.Target with { SenderAddress = "relay@example.org" }), Rule(2, "two.example", second.Target));
            string[] both = { "a@one.example", "b@two.example" };

            server.Send(new Dictionary<string, string>(), both, Array.Empty<string>(), "from@example.com", both, "compose", "<p>x</p>");
            server.Send(new Dictionary<string, string>(), new[] { both[0] }, Array.Empty<string>(), "from@example.com", new[] { both[0] }, "one server", "<p>x</p>");
            MimeMessage raw = MimeMessage.Load(new MemoryStream(Encoding.ASCII.GetBytes("From: Name <from@example.com>\r\nTo: a@one.example\r\nSubject: raw\r\n\r\nbody\r\n")));
            server.SendRaw(raw, "from@example.com", both);

            first.Received.Should().HaveCount(3).And.OnlyContain(r => r.From == "relay@example.org" && r.Message.From.ToString() == "relay@example.org");
            second.Received.Should().HaveCount(2).And.OnlyContain(r => r.From == "from@example.com" && r.Message.From.Mailboxes.Single().Address == "from@example.com");
            second.Received[1].Message.From.ToString().Should().Contain("Name", "a rule without a sender address does not change the message");
        }

        [Fact]
        public void NullSender_OfABounce_IsRelayed()
        {
            var target = StartTarget();
            FakeSmtpServer server = CreateServer(Rule(1, "one.example", target.Target));

            RelayResult result = server.TryRelayMessage(Stored("", "a@one.example"), null);

            result.Exceptions.Should().BeEmpty();
            target.Received.Single().From.Should().BeNullOrEmpty();
        }

        [Fact]
        public void MessageWithoutAUsableFromHeader_IsRelayedWithTheEnvelopeSender()
        {
            var target = StartTarget();
            FakeSmtpServer server = CreateServer(Rule(1, "one.example", target.Target));
            DbModel.Message message = Stored("envelope@example.com", "a@one.example");
            message.Data = Encoding.ASCII.GetBytes("Subject: no From header\r\n\r\nbody\r\n");

            RelayResult result = server.TryRelayMessage(message, null);

            result.Exceptions.Should().BeEmpty();
            target.Received.Single().From.Should().Be("envelope@example.com");
        }

        [Fact]
        public void OneInvalidRedirectAddress_DoesNotStopTheOthers()
        {
            var target = StartTarget();
            var rule = Rule(1, "one.example", target.Target, "not an address <", "ok@two.example");
            FakeSmtpServer server = CreateServer(rule);

            RelayResult result = server.TryRelayMessage(Stored("sender@example.com", "a@one.example"), null);

            result.Exceptions.Should().ContainSingle();
            result.RelayRecipients.Select(r => r.Email).Should().Equal("ok@two.example");
            target.Received.Should().ContainSingle();
        }

        private static RelayRuleInput Input(long? id, string host, string password) => new()
        {
            Id = id, Name = "partner", Action = "FORWARD", Scope = "BOTH", TargetHost = host, TargetLogin = "relay-user", TargetPassword = password,
            Conditions = new List<RelayRuleConditionInput> { new() { Type = "RECIPIENT_DOMAIN", Value = "one.example" } },
        };

        [Theory]
        [InlineData("smtp.example.com", null, true, "secret-1")]
        [InlineData("SMTP.example.com", "", true, "secret-1")]
        [InlineData("other.example.com", "secret-2", true, "secret-2")]
        [InlineData("other.example.com", null, false, "secret-1")]
        [InlineData("other.example.com", "", false, "secret-1")]
        public async Task StoredPassword_IsNeverMovedToAnotherServer(string host, string password, bool accepted, string storedAfter)
        {
            using var sqlite = new SqliteInMemory();
            using var db = new FakeSmtpDbContext(sqlite.ContextOptions);
            var service = new RelayRuleAdministrationService(db, new TestOptionsMonitor<RelayOptions>(new RelayOptions { Enabled = true }),
                Substitute.For<Huherko.FakeSmtp.Server.Audit.IAuditLog>());
            var saved = await service.ReplaceAsync(Guid.NewGuid(), new RelayRulesInput { Rules = new() { Input(null, "smtp.example.com", "secret-1") } });
            saved.Succeeded.Should().BeTrue();

            var result = await service.ReplaceAsync(Guid.NewGuid(), new RelayRulesInput { Rules = new() { Input(saved.Rules.Rules[0].Id, host, password) } });

            result.Succeeded.Should().Be(accepted);
            if (!accepted)
            {
                result.Errors.Should().ContainKey("rules[0].targetPassword");
            }

            using var check = new FakeSmtpDbContext(sqlite.ContextOptions);
            check.RelayRules.Single().TargetPassword.Should().Be(storedAfter);
        }
    }
}
