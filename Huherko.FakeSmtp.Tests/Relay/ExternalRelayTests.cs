using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using CommandLiners;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>
    /// Etap 10b (ADR-012, ADR-028): zewnętrzny relay i dostarczanie (auto-relay, ręczny relay, odpowiedź,
    /// nowa wiadomość) są domyślnie wyłączone i bez jawnej zgody administratora nic nie łączy się z serwerem SMTP.
    /// Fabryka klienta SMTP liczy wywołania: brak wywołania = brak próby połączenia na zewnątrz.
    /// </summary>
    public class ExternalRelayTests
    {
        private sealed class Harness
        {
            public int FactoryCalls;
            public FakeSmtpServer Server;
        }

        private static Harness CreateServer(RelayOptions relayOptions)
        {
            var harness = new Harness();
            var relayMonitor = new TestOptionsMonitor<RelayOptions>(relayOptions);
            var serverMonitor = new TestOptionsMonitor<ServerOptions>(new ServerOptions());
            harness.Server = new FakeSmtpServer(
                Substitute.For<IServiceScopeFactory>(),
                serverMonitor,
                relayMonitor,
                Substitute.For<INotificationsSender>(),
                _ =>
                {
                    harness.FactoryCalls++;
                    // null = „opcje niekompletne”: TryRelayMessage zapisuje błąd, Send rzuca wyjątek; nic nie wychodzi z testu.
                    return (SmtpClient)null;
                },
                Substitute.For<ITaskQueue>(),
                new ScriptingHost(relayMonitor, serverMonitor));
            return harness;
        }

        private static DbModel.Message CreateMessage(string to = "auto@relay.test")
        {
            string mime = $"From: sender@example.com\r\nTo: {to}\r\nSubject: relay test\r\nMessage-ID: <relay-test@example.com>\r\n\r\nbody\r\n";
            return new DbModel.Message
            {
                Id = Guid.NewGuid(),
                From = "sender@example.com",
                To = to,
                Subject = "relay test",
                ReceivedDate = DateTime.UtcNow,
                Data = Encoding.ASCII.GetBytes(mime),
                Session = new DbModel.Session { StartDate = DateTime.UtcNow },
            };
        }

        private static RelayOptions ConfiguredRelay(bool enabled) => new RelayOptions
        {
            Enabled = enabled,
            SmtpServer = "relay.example.test",
            SmtpPort = 2525,
            AutomaticEmails = new[] { "auto@relay.test" },
            AutomaticRelayExpression = "true",
        };

        [Fact]
        public void RelayOptions_AreDisabledByDefault()
        {
            var options = new RelayOptions();
            options.Enabled.Should().BeFalse();
            options.IsExternalDeliveryAllowed.Should().BeFalse();
            new RelayOptions { SmtpServer = "relay.example.test" }.IsExternalDeliveryAllowed.Should().BeFalse("sam serwer SMTP nie jest zgodą");
            new RelayOptions { Enabled = true }.IsExternalDeliveryAllowed.Should().BeFalse("zgoda bez serwera niczego nie wysyła");
            new RelayOptions { Enabled = true, SmtpServer = "relay.example.test" }.IsExternalDeliveryAllowed.Should().BeTrue();
        }

        [Fact]
        public void DefaultAppSettings_HaveSafeDefaults()
        {
            string path = Path.GetFullPath("../../../../Huherko.FakeSmtp/appsettings.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            var relay = doc.RootElement.GetProperty("RelayOptions");
            relay.GetProperty("Enabled").GetBoolean().Should().BeFalse("External Relay / External Delivery = OFF");
            relay.GetProperty("SmtpServer").GetString().Should().BeEmpty();

            var server = doc.RootElement.GetProperty("ServerOptions");
            server.GetProperty("MaxMessageSize").GetInt64().Should().Be(50L * 1024 * 1024, "Max Message Size = 50 MB");
            server.GetProperty("Urls").GetString().Should().Be("http://127.0.0.1:5000", "Admin Web Binding = 127.0.0.1");
            server.GetProperty("ImapAllowAnonymous").GetBoolean().Should().BeFalse();
            server.GetProperty("Pop3AllowAnonymous").GetBoolean().Should().BeFalse();
            server.GetProperty("Pop3DeleteEnabled").GetBoolean().Should().BeFalse();
        }

        [Fact]
        public void CommandLine_RelayEnabledFlag_IsParsed_AndAbsentFlagDoesNotEnable()
        {
            var withFlag = new CommandLineOptions();
            new ConfigurationBuilder().AddCommandLineOptions(CommandLineParser.TryParseCommandLine(new[] { "--relayenabled" }, false))
                .Build().Bind(withFlag);
            withFlag.RelayOptions.Enabled.Should().BeTrue();

            var withoutFlag = new CommandLineOptions();
            new ConfigurationBuilder().AddCommandLineOptions(CommandLineParser.TryParseCommandLine(new[] { "--relaysmtpserver=relay.example.test" }, false))
                .Build().Bind(withoutFlag);
            withoutFlag.RelayOptions.SmtpServer.Should().Be("relay.example.test");
            withoutFlag.RelayOptions.Enabled.Should().BeNull("bez flagi obowiązuje wartość z appsettings (false)");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TryRelayMessage_WhenDisabled_DoesNotContactRelayServer_EvenWhenConfigured(bool manualOverride)
        {
            var harness = CreateServer(ConfiguredRelay(enabled: false));

            var result = harness.Server.TryRelayMessage(CreateMessage(),
                manualOverride ? new[] { MailboxAddress.Parse("someone@external.test") } : null);

            harness.FactoryCalls.Should().Be(0);
            result.WasBlocked.Should().BeTrue();
            result.BlockedReason.Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
            result.WasRelayed.Should().BeFalse();
            result.Exceptions.Should().BeEmpty("blokada to nie błąd relay, nie trafia do RelayError wiadomości");
        }

        [Fact]
        public void TryRelayMessage_WhenEnabledWithoutSmtpServer_IsBlockedAsNotConfigured()
        {
            var harness = CreateServer(new RelayOptions { Enabled = true, AutomaticEmails = new[] { "auto@relay.test" } });

            var result = harness.Server.TryRelayMessage(CreateMessage(), new[] { MailboxAddress.Parse("someone@external.test") });

            harness.FactoryCalls.Should().Be(0);
            result.WasBlocked.Should().BeTrue();
            result.BlockedReason.Should().Be(ExternalDeliveryDisabledException.NotConfiguredMessage);
        }

        [Fact]
        public void TryRelayMessage_WhenEnabled_AttemptsManualRelay()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true));

            var result = harness.Server.TryRelayMessage(CreateMessage(),
                new[] { MailboxAddress.Parse("one@external.test"), MailboxAddress.Parse("two@external.test") });

            result.WasBlocked.Should().BeFalse();
            harness.FactoryCalls.Should().Be(2, "jedna próba połączenia na odbiorcę");
            result.Exceptions.Should().HaveCount(2);
        }

        [Fact]
        public void TryRelayMessage_WhenEnabled_AttemptsAutomaticRelay()
        {
            var harness = CreateServer(new RelayOptions
            {
                Enabled = true,
                SmtpServer = "relay.example.test",
                AutomaticEmails = new[] { "auto@relay.test" },
            });

            var result = harness.Server.TryRelayMessage(CreateMessage("auto@relay.test"), null);

            result.WasBlocked.Should().BeFalse();
            harness.FactoryCalls.Should().Be(1);

            var notMatching = harness.Server.TryRelayMessage(CreateMessage("other@example.com"), null);
            notMatching.WasBlocked.Should().BeFalse();
            harness.FactoryCalls.Should().Be(1, "adres spoza AutomaticEmails nie jest przekazywany");
        }

        [Fact]
        public void Send_WhenDisabled_ThrowsClearError_WithoutContactingRelayServer()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: false));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage("*disabled*Settings > Message Relay*");
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void Send_WhenEnabledWithoutSmtpServer_ThrowsNotConfigured()
        {
            var harness = CreateServer(new RelayOptions { Enabled = true });

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage(ExternalDeliveryDisabledException.NotConfiguredMessage);
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void Send_WhenEnabled_UsesRelayServer()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            // Fabryka testu zwraca null, więc upstreamowy błąd „must be configured”, ale po próbie użycia relay.
            send.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<ExternalDeliveryDisabledException>();
            harness.FactoryCalls.Should().Be(1);
        }

        [Fact]
        public void GetBlockedReason_CoversAllStates()
        {
            ExternalDeliveryDisabledException.GetBlockedReason(null).Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { SmtpServer = "x" }).Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { Enabled = true }).Should().Be(ExternalDeliveryDisabledException.NotConfiguredMessage);
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { Enabled = true, SmtpServer = "x" }).Should().BeNull();
        }
    }
}
