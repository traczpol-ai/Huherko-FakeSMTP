using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>ADR-048: zapis, walidacja, wersje, audyt i test reguł relay (SQLite z migracjami) oraz odczyt przez dostawcę.</summary>
    public class RelayRuleAdministrationServiceTests : IDisposable
    {
        private readonly SqliteInMemory sqlite = new();
        private readonly FakeSmtpDbContext db;
        private readonly IAuditLog audit = Substitute.For<IAuditLog>();
        private readonly List<AuditEntry> auditEntries = new();
        private readonly RelayRuleAdministrationService service;

        public RelayRuleAdministrationServiceTests()
        {
            db = new FakeSmtpDbContext(sqlite.ContextOptions);
            audit.RecordAsync(Arg.Do<AuditEntry>(auditEntries.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
            service = new RelayRuleAdministrationService(db,
                new TestOptionsMonitor<RelayOptions>(new RelayOptions { Enabled = true, SmtpServer = "relay.test" }), audit);
        }

        public void Dispose()
        {
            db.Dispose();
            sqlite.Dispose();
        }

        private static RelayRuleInput Rule(string name, string action, string scope, params (string Type, string Value)[] conditions) => new()
        {
            Name = name,
            Action = action,
            Scope = scope,
            TargetHost = string.Equals(action, "BLOCK", StringComparison.OrdinalIgnoreCase) ? null : "relay.test",
            Conditions = conditions.Select(c => new RelayRuleConditionInput { Type = c.Type, Value = c.Value }).ToList(),
        };

        [Fact]
        public async Task Get_WithoutRules_IsEmpty_NoDefaults()
        {
            var view = await service.GetAsync();
            view.Rules.Should().BeEmpty();
            view.RelayEnabled.Should().BeTrue();
            view.ExternalDeliveryAllowed.Should().BeTrue();
            view.Version.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public async Task Replace_SavesNormalizedRulesInOrder_AndRecordsAudit()
        {
            var redirect = Rule("Przekierowanie QA", "redirect", "both", ("SOURCE_HOST", "*.Lab.Test"));
            redirect.RedirectTo = new List<string> { "QA <QA@Team.test>", "qa@team.test" };

            var result = await service.ReplaceAsync(Guid.NewGuid(), new RelayRulesInput
            {
                Rules = new List<RelayRuleInput>
                {
                    Rule("Blokada", "BLOCK", null, ("RECIPIENT_EMAIL", "CEO@Customer.test")),
                    redirect,
                    Rule("Klient", null, "MANUAL", ("RECIPIENT_DOMAIN", "customer.test"), ("RECIPIENT_DOMAIN", "customer.test"), ("SOURCE_IP", "10.0.0.0/8")),
                },
            });

            result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors.Select(e => e.Key + ": " + string.Join(",", e.Value))));
            var rules = result.Rules.Rules;
            rules.Select(r => r.Name).Should().Equal("Blokada", "Przekierowanie QA", "Klient");
            rules[0].Action.Should().Be("BLOCK");
            rules[0].Scope.Should().Be("AUTOMATIC", "domyślny zakres");
            rules[0].Conditions.Single().Value.Should().Be("ceo@customer.test");
            rules[1].RedirectTo.Should().Equal("qa@team.test");
            rules[1].Conditions.Single().Value.Should().Be("*.lab.test");
            rules[2].Action.Should().Be("FORWARD", "domyślna akcja");
            rules[2].Conditions.Should().HaveCount(2, "zduplikowany warunek zapisany raz");

            auditEntries.Should().ContainSingle(e => e.Action == AuditActions.RelayRulesReplaced);

            var provider = new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite));
            provider.GetEnabledRules().Select(r => r.Name).Should().Equal("Blokada", "Przekierowanie QA", "Klient");
        }

        [Fact]
        public async Task Replace_InvalidInput_ReturnsFieldErrors_AndSavesNothing()
        {
            var noTargets = Rule("redirect", "REDIRECT", null, ("SENDER_DOMAIN", "a.test"));
            var targetsOnForward = Rule("forward", "FORWARD", null, ("SENDER_DOMAIN", "a.test"));
            targetsOnForward.RedirectTo = new List<string> { "x@y.test" };

            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput>
                {
                    Rule("", "FORWARD", null, ("SOURCE_IP", "300.0.0.1")),
                    Rule("x", "SEND", "SOMETIMES", ("NOPE", "v")),
                    Rule("no conditions", "FORWARD", null),
                    noTargets,
                    targetsOnForward,
                    Rule("numeric enum", "1", null, ("1", "a@b.test")),
                },
            });

            result.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            result.Errors.Keys.Should().Contain(new[]
            {
                "rules[0].name", "rules[0].conditions[0].value", "rules[1].action", "rules[1].scope", "rules[1].conditions[0].type",
                "rules[2].conditions", "rules[3].redirectTo", "rules[4].redirectTo", "rules[5].action", "rules[5].conditions[0].type",
            });
            db.RelayRules.Count().Should().Be(0);
            auditEntries.Should().BeEmpty();
        }

        [Fact]
        public async Task Replace_TargetServer_IsValidatedAndNormalized()
        {
            var ok = Rule("own server", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            ok.TargetHost = " SMTP.Partner.Example. ";
            ok.TargetTlsMode = "starttls";
            var okIp = Rule("ip", "REDIRECT", null, ("RECIPIENT_DOMAIN", "b.test"));
            okIp.RedirectTo = new List<string> { "qa@team.test" };
            okIp.TargetHost = "[2001:db8::25]";
            okIp.TargetPort = 2525;

            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { ok, okIp } });
            result.Succeeded.Should().BeTrue();
            result.Rules.Rules[0].TargetHost.Should().Be("smtp.partner.example");
            result.Rules.Rules[0].TargetPort.Should().Be(25, "domyślny port");
            result.Rules.Rules[0].TargetTlsMode.Should().Be("StartTls");
            result.Rules.Rules[1].TargetHost.Should().Be("2001:db8::25");
            result.Rules.Rules[1].TargetTlsMode.Should().Be("Auto");

            var snapshot = new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite)).GetEnabledRules();
            snapshot[1].Target.Should().Be(new RelayTargetServer("2001:db8::25", 2525, MailKit.Security.SecureSocketOptions.Auto));
            snapshot[1].Target.ToString().Should().Be("[2001:db8::25]:2525");

            var badHost = Rule("bad host", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            badHost.TargetHost = "smtp.example.com:25";
            var badPort = Rule("bad port", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            badPort.TargetHost = "smtp.example.com";
            badPort.TargetPort = 70000;
            var badTls = Rule("bad tls", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            badTls.TargetHost = "smtp.example.com";
            badTls.TargetTlsMode = "Maybe";
            var portWithoutHost = Rule("port only", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            portWithoutHost.TargetHost = "";
            portWithoutHost.TargetPort = 2525;
            var block = Rule("block", "BLOCK", null, ("RECIPIENT_DOMAIN", "a.test"));
            block.TargetHost = "smtp.example.com";

            var invalid = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { badHost, badPort, badTls, portWithoutHost, block } });
            invalid.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            invalid.Errors.Keys.Should().Contain(new[]
            {
                "rules[0].targetHost", "rules[1].targetPort", "rules[2].targetTlsMode", "rules[3].targetHost", "rules[4].targetHost",
            });
        }

        [Fact]
        public async Task Replace_RuleWithoutServer_IsRejected_ExceptBlock()
        {
            var forward = Rule("no server", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            forward.TargetHost = null;
            var block = Rule("block", "BLOCK", null, ("RECIPIENT_DOMAIN", "b.test"));

            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { forward, block } });
            result.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            result.Errors.Keys.Should().Equal("rules[0].targetHost");
            result.Errors["rules[0].targetHost"].Single().Should().Contain("target server");
        }

        [Fact]
        public async Task Replace_StoresLoginPasswordAndSender_NeverReturnsPassword_AndKeepsItWhenBlank()
        {
            var rule = Rule("with login", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            rule.TargetLogin = " relay-user ";
            rule.TargetPassword = "S3cret-value";
            rule.SenderAddress = " <Noreply@Example.TEST> ";

            var saved = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { rule } });
            saved.Succeeded.Should().BeTrue();
            var view = saved.Rules.Rules.Single();
            view.TargetLogin.Should().Be("relay-user");
            view.HasTargetPassword.Should().BeTrue();
            view.SenderAddress.Should().Be("noreply@example.test");
            System.Text.Json.JsonSerializer.Serialize(saved.Rules).Should().NotContain("S3cret-value");

            var snapshot = new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite)).GetEnabledRules().Single();
            snapshot.Target.Login.Should().Be("relay-user");
            snapshot.Target.Password.Should().Be("S3cret-value");
            snapshot.Target.SenderAddress.Should().Be("noreply@example.test");
            snapshot.Target.ToString().Should().NotContain("S3cret");

            // Blank password with the same login and rule id keeps the stored password; a new login without a password drops it.
            var keep = Rule("with login", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            keep.Id = view.Id;
            keep.TargetLogin = "relay-user";
            var kept = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { keep } });
            kept.Succeeded.Should().BeTrue();
            new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite)).GetEnabledRules().Single().Target.Password.Should().Be("S3cret-value");

            var other = Rule("with login", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            other.Id = kept.Rules.Rules.Single().Id;
            other.TargetLogin = "someone-else";
            (await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { other } })).Succeeded.Should().BeTrue();
            new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite)).GetEnabledRules().Single().Target.Password.Should().BeNull();
        }

        [Fact]
        public async Task Replace_InvalidCredentialsAndSender_AreReportedPerField()
        {
            var passwordWithoutLogin = Rule("a", "FORWARD", null, ("RECIPIENT_DOMAIN", "a.test"));
            passwordWithoutLogin.TargetPassword = "x";
            var badSender = Rule("b", "FORWARD", null, ("RECIPIENT_DOMAIN", "b.test"));
            badSender.SenderAddress = "not-an-address";

            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { passwordWithoutLogin, badSender } });
            result.Errors.Keys.Should().Contain(new[] { "rules[0].targetPassword", "rules[1].senderAddress" });
        }

        [Fact]
        public async Task Replace_WithStaleVersion_IsConflict()
        {
            string v0 = (await service.GetAsync()).Version;
            (await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                ExpectedVersion = v0,
                Rules = new List<RelayRuleInput> { Rule("a", null, null, ("SENDER_DOMAIN", "a.test")) },
            })).Succeeded.Should().BeTrue();

            var stale = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { ExpectedVersion = v0, Rules = new List<RelayRuleInput>() });
            stale.Outcome.Should().Be(RelayRulesOutcome.Conflict);
            db.RelayRules.Count().Should().Be(1);
        }

        [Fact]
        public async Task Replace_EmptyList_RemovesAllRules()
        {
            await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { Rule("a", null, null, ("SENDER_DOMAIN", "a.test")) } });
            (await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput>() })).Succeeded.Should().BeTrue();
            db.RelayRules.Count().Should().Be(0);
            db.RelayRuleConditions.Count().Should().Be(0);
        }

        [Fact]
        public async Task Replace_WithoutRulesList_IsInvalid()
        {
            (await service.ReplaceAsync(Guid.Empty, new RelayRulesInput())).Outcome.Should().Be(RelayRulesOutcome.Invalid);
        }

        [Fact]
        public async Task DisabledRule_IsSavedButNotUsed()
        {
            var rule = Rule("off", null, null, ("RECIPIENT_DOMAIN", "customer.test"));
            rule.IsEnabled = false;
            await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { rule } });

            (await service.GetAsync()).Rules.Single().IsEnabled.Should().BeFalse();
            new EfRelayRuleProvider(new SingleContextScopeFactory(sqlite)).GetEnabledRules().Should().BeEmpty();

            var test = await service.TestAsync(new RelayRuleTestInput { Sender = "a@b.test", Recipients = new List<string> { "x@customer.test" } });
            test.Test.Decisions.Single().Action.Should().Be("NO_MATCH");
        }

        [Fact]
        public async Task Test_WithMessageFromDatabase_AndProposedRules()
        {
            var message = new Message
            {
                Id = Guid.NewGuid(),
                From = "bounce@mailer.test",
                To = "x@customer.test",
                ReceivedDate = DateTime.UtcNow,
                Data = Encoding.ASCII.GetBytes("Received: from mx.partner.test (mx.partner.test [198.51.100.7]) by gw.local; Sun, 6 Dec 2026 10:00:00 +0000\r\nFrom: a@brand.test\r\nSubject: s\r\n\r\nb\r\n"),
                AclDataSource = MessageAclDataSource.Smtp,
                EnvelopeFrom = "bounce@mailer.test",
                EnvelopeFromDomain = "mailer.test",
                Recipients = new List<MessageRecipient>
                {
                    new() { Address = "x@customer.test", NormalizedAddress = "x@customer.test", Domain = "customer.test", IsDelivered = true },
                    new() { Address = "other@customer.test", NormalizedAddress = "other@customer.test", Domain = "customer.test", IsDelivered = false },
                },
            };
            db.Messages.Add(message);
            await db.SaveChangesAsync();

            var result = await service.TestAsync(new RelayRuleTestInput
            {
                MessageId = message.Id,
                Rules = new List<RelayRuleInput>
                {
                    Rule("manual only", null, "MANUAL", ("RELAY_IP", "198.51.100.0/24")),
                    Rule("partner", null, "AUTOMATIC", ("RELAY_HOST", "mx.partner.test")),
                },
            });

            result.Succeeded.Should().BeTrue();
            result.Test.Mode.Should().Be("AUTOMATIC");
            result.Test.Facts.ReceivedHosts.Should().Contain("mx.partner.test");
            result.Test.Facts.ReceivedIps.Should().Contain("198.51.100.7");
            var decision = result.Test.Decisions.Single();
            decision.Recipient.Should().Be("x@customer.test", "tylko odbiorcy dostarczeni do tej kopii");
            decision.RuleIndex.Should().Be(1);
            decision.Targets.Should().Equal("x@customer.test");
            decision.Server.Should().Be("relay.test:25", "serwer pochodzi z reguły");

            var manual = await service.TestAsync(new RelayRuleTestInput { MessageId = message.Id, Mode = "manual", Rules = new List<RelayRuleInput>
            {
                Rule("manual only", null, "MANUAL", ("RELAY_IP", "198.51.100.0/24")),
            } });
            manual.Test.Decisions.Single().RuleIndex.Should().Be(0);

            (await service.TestAsync(new RelayRuleTestInput { MessageId = Guid.NewGuid() })).Outcome.Should().Be(RelayRulesOutcome.NotFound);
        }

        [Fact]
        public async Task Test_ValidatesManualInput()
        {
            var result = await service.TestAsync(new RelayRuleTestInput { Sender = "nope", ClientIp = "x", ClientName = "[1.2.3.4]", Mode = "SOMETIMES" });
            result.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            result.Errors.Keys.Should().Contain(new[] { "sender", "clientIp", "clientName", "mode" });
        }

        /// <summary>Fabryka zakresów zwracająca kontekst na tej samej bazie w pamięci.</summary>
        private sealed class SingleContextScopeFactory : IServiceScopeFactory
        {
            private readonly SqliteInMemory sqlite;

            public SingleContextScopeFactory(SqliteInMemory sqlite)
            {
                this.sqlite = sqlite;
            }

            public IServiceScope CreateScope()
            {
                var services = new ServiceCollection();
                services.AddScoped(_ => new FakeSmtpDbContext(sqlite.ContextOptions));
                return services.BuildServiceProvider().CreateScope();
            }
        }
    }
}
