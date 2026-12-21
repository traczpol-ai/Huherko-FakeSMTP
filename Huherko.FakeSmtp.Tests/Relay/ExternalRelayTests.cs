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
using Huherko.FakeSmtp.DbModel;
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
            public List<RelayOptions> FactoryOptions = new();
            public FakeSmtpServer Server;
        }

        /// <summary>ADR-048: reguła przepuszczająca wszystko w obu trybach (do testów samej zgody i fabryki klienta).</summary>
        internal static RelayRuleSnapshot AllowAllRule(RelayRuleScope scope = RelayRuleScope.BOTH, bool withServer = true) => new RelayRuleSnapshot
        {
            Id = 1,
            Name = "allow all (test)",
            Action = RelayRuleAction.FORWARD,
            Scope = scope,
            Target = withServer ? new RelayTargetServer("relay.example.test", 2525, MailKit.Security.SecureSocketOptions.Auto) : null,
            Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>>
            {
                [RelayRuleConditionType.RECIPIENT_DOMAIN] = new[] { "relay.test", "external.test", "example.com" },
            },
        };

        private static Harness CreateServer(RelayOptions relayOptions, params RelayRuleSnapshot[] rules)
        {
            var harness = new Harness();
            var relayMonitor = new TestOptionsMonitor<RelayOptions>(relayOptions);
            var serverMonitor = new TestOptionsMonitor<ServerOptions>(new ServerOptions());
            harness.Server = new FakeSmtpServer(
                Substitute.For<IServiceScopeFactory>(),
                serverMonitor,
                relayMonitor,
                Substitute.For<INotificationsSender>(),
                o =>
                {
                    harness.FactoryCalls++;
                    harness.FactoryOptions.Add(o);
                    // null = „opcje niekompletne”: TryRelayMessage zapisuje błąd, Send rzuca wyjątek; nic nie wychodzi z testu.
                    return (SmtpClient)null;
                },
                Substitute.For<ITaskQueue>(),
                new ScriptingHost(relayMonitor, serverMonitor),
                relayRuleProvider: new StaticRelayRuleProvider(rules));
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
            // ADR-048: dawne ustawienia auto-relay są ignorowane (bez reguł nic nie wychodzi).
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
            new RelayOptions { Enabled = true }.IsExternalDeliveryAllowed.Should().BeTrue("ADR-090: serwer wskazuje reguła, zgoda wystarcza");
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
        public void TryRelayMessage_WhenRuleHasNoServer_IsBlockedAsNotConfigured()
        {
            var harness = CreateServer(new RelayOptions { Enabled = true, AutomaticEmails = new[] { "auto@relay.test" } }, AllowAllRule(withServer: false));

            var result = harness.Server.TryRelayMessage(CreateMessage(), new[] { MailboxAddress.Parse("someone@external.test") });

            harness.FactoryCalls.Should().Be(0);
            result.WasBlocked.Should().BeTrue();
            result.BlockedReason.Should().Be(ExternalDeliveryDisabledException.NotConfiguredMessage);
        }

        [Fact]
        public void TryRelayMessage_WhenEnabled_AttemptsManualRelay()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), AllowAllRule());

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
            }, new RelayRuleSnapshot
            {
                Id = 7,
                Name = "auto",
                Action = RelayRuleAction.FORWARD,
                Scope = RelayRuleScope.AUTOMATIC,
                Target = new RelayTargetServer("relay.example.test", 2525, MailKit.Security.SecureSocketOptions.Auto),
                Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>>
                {
                    [RelayRuleConditionType.RECIPIENT_EMAIL] = new[] { "auto@relay.test" },
                },
            });

            var result = harness.Server.TryRelayMessage(CreateMessage("auto@relay.test"), null);

            result.WasBlocked.Should().BeFalse();
            harness.FactoryCalls.Should().Be(1);

            var notMatching = harness.Server.TryRelayMessage(CreateMessage("other@example.com"), null);
            notMatching.WasBlocked.Should().BeFalse();
            harness.FactoryCalls.Should().Be(1, "adres, do którego nie pasuje żadna reguła, nie jest przekazywany");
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
        public void Send_WhenRuleHasNoServer_ThrowsNotConfigured()
        {
            var harness = CreateServer(new RelayOptions { Enabled = true }, AllowAllRule(withServer: false));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage(ExternalDeliveryDisabledException.NotConfiguredMessage);
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void Send_WhenEnabled_UsesRelayServer()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), AllowAllRule(RelayRuleScope.MANUAL));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            // Fabryka testu zwraca null, więc upstreamowy błąd „must be configured”, ale po próbie użycia relay.
            send.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<ExternalDeliveryDisabledException>();
            harness.FactoryCalls.Should().Be(1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TryRelayMessage_WhenEnabledWithoutRules_BlocksEverything_EvenWithLegacyAutoRelaySettings(bool manualOverride)
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true));

            var result = harness.Server.TryRelayMessage(CreateMessage(),
                manualOverride ? new[] { MailboxAddress.Parse("someone@external.test") } : null);

            harness.FactoryCalls.Should().Be(0, "brak reguł administratora = żadna wiadomość nie wychodzi");
            result.WasBlocked.Should().BeTrue();
            result.BlockedReason.Should().Be(ExternalDeliveryDisabledException.NoRulesMessage);
            result.WasRelayed.Should().BeFalse();
        }

        [Fact]
        public void TryRelayMessage_ManualRelay_WithoutManualRule_IsBlocked()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), AllowAllRule(RelayRuleScope.AUTOMATIC));

            var result = harness.Server.TryRelayMessage(CreateMessage(), new[] { MailboxAddress.Parse("someone@external.test") });

            harness.FactoryCalls.Should().Be(0);
            result.WasBlocked.Should().BeTrue();
            result.BlockedReason.Should().Contain("someone@external.test");
        }

        [Fact]
        public void TryRelayMessage_ManualRelay_WithOneAddressNotAllowed_SendsNothing()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), AllowAllRule(RelayRuleScope.MANUAL));

            var result = harness.Server.TryRelayMessage(CreateMessage(),
                new[] { MailboxAddress.Parse("ok@external.test"), MailboxAddress.Parse("bad@elsewhere.test") });

            harness.FactoryCalls.Should().Be(0, "ręczna wysyłka jest odrzucana w całości, gdy choć jeden adres nie jest dozwolony");
            result.BlockedReason.Should().Contain("bad@elsewhere.test").And.NotContain("ok@external.test");
        }

        [Fact]
        public void TryRelayMessage_Redirect_SendsToTargetsInsteadOfRecipient()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), new RelayRuleSnapshot
            {
                Id = 3,
                Name = "redirect",
                Action = RelayRuleAction.REDIRECT,
                Scope = RelayRuleScope.AUTOMATIC,
                RedirectTo = new[] { "qa@team.test", "archive@team.test" },
                Target = new RelayTargetServer("relay.example.test", 2525, MailKit.Security.SecureSocketOptions.Auto),
                Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>>
                {
                    [RelayRuleConditionType.SENDER_DOMAIN] = new[] { "example.com" },
                },
            });

            var result = harness.Server.TryRelayMessage(CreateMessage("a@customer.test, b@customer.test"), null);

            harness.FactoryCalls.Should().Be(2, "dwa adresy docelowe, bez duplikatów mimo dwóch odbiorców");
            result.Exceptions.Keys.Select(k => k.Address).Should().BeEquivalentTo(new[] { "qa@team.test", "archive@team.test" });
        }

        [Fact]
        public void Send_WhenEnabledWithoutRules_IsBlocked()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage(ExternalDeliveryDisabledException.NoRulesMessage);
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void Send_ToAddressNotAllowedByRules_IsBlocked()
        {
            var harness = CreateServer(ConfiguredRelay(enabled: true), AllowAllRule(RelayRuleScope.MANUAL));

            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test", "Boss <boss@other.test>" }, "subject", "<p>body</p>");

            send.Should().Throw<ExternalDeliveryDisabledException>().WithMessage("*boss@other.test*");
            harness.FactoryCalls.Should().Be(0);
        }

        [Fact]
        public void RuleWithOwnServer_UsesThatServerAndItsOwnCredentials_IgnoringSettingsCredentials()
        {
            var target = new RelayTargetServer("smtp.partner.test", 2526, MailKit.Security.SecureSocketOptions.StartTls)
            {
                Login = "rule-user",
                Password = "rule-pass",
            };
            var rule = new RelayRuleSnapshot
            {
                Id = 9,
                Name = "partner",
                Action = RelayRuleAction.FORWARD,
                Scope = RelayRuleScope.BOTH,
                Target = target,
                Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>>
                {
                    [RelayRuleConditionType.RECIPIENT_DOMAIN] = new[] { "relay.test", "external.test" },
                },
            };
            var harness = CreateServer(new RelayOptions { Enabled = true, Login = "settings-user", Password = "settings-pass" }, rule);

            harness.Server.TryRelayMessage(CreateMessage(), null).WasBlocked.Should().BeFalse();
            Action send = () => harness.Server.Send(new Dictionary<string, string>(), new[] { "to@external.test" }, Array.Empty<string>(),
                "from@example.com", new[] { "to@external.test" }, "subject", "<p>body</p>");
            send.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<ExternalDeliveryDisabledException>();

            harness.FactoryOptions.Should().HaveCount(2);
            harness.FactoryOptions.Should().AllSatisfy(o =>
            {
                o.SmtpServer.Should().Be("smtp.partner.test");
                o.SmtpPort.Should().Be(2526);
                o.TlsMode.Should().Be(MailKit.Security.SecureSocketOptions.StartTls);
                o.Login.Should().Be("rule-user", "ADR-090: login i hasło pochodzą z reguły, nie z ustawień");
                o.Password.Should().Be("rule-pass");
                o.Enabled.Should().BeTrue();
            });
        }

        [Fact]
        public void AutomaticRelay_RuleWithoutServer_IsSkipped_OtherRuleStillSends()
        {
            var own = new RelayRuleSnapshot
            {
                Id = 1, Name = "own", Action = RelayRuleAction.FORWARD, Scope = RelayRuleScope.AUTOMATIC,
                Target = new RelayTargetServer("192.0.2.25", 25, MailKit.Security.SecureSocketOptions.None),
                Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>> { [RelayRuleConditionType.RECIPIENT_EMAIL] = new[] { "a@customer.test" } },
            };
            var settings = new RelayRuleSnapshot
            {
                Id = 2, Name = "settings", Action = RelayRuleAction.FORWARD, Scope = RelayRuleScope.AUTOMATIC,
                Conditions = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>> { [RelayRuleConditionType.RECIPIENT_EMAIL] = new[] { "b@customer.test" } },
            };
            var harness = CreateServer(new RelayOptions { Enabled = true }, own, settings);

            harness.Server.TryRelayMessage(CreateMessage("a@customer.test, b@customer.test"), null);

            harness.FactoryOptions.Select(o => o.SmtpServer).Should().Equal("192.0.2.25");
        }

        [Fact]
        public void GetBlockedReason_CoversAllStates()
        {
            ExternalDeliveryDisabledException.GetBlockedReason(null).Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { SmtpServer = "x" }).Should().Be(ExternalDeliveryDisabledException.DisabledMessage);
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { Enabled = true }).Should().BeNull();
            ExternalDeliveryDisabledException.GetBlockedReason(new RelayOptions { Enabled = true, SmtpServer = "x" }).Should().BeNull();
        }
    }
}
