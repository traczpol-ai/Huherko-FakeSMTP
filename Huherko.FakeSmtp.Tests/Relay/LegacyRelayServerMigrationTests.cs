using System;
using System.Linq;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>ADR-090: the former global relay server is copied into rules that have no server of their own.</summary>
    public class LegacyRelayServerMigrationTests : IDisposable
    {
        private readonly SqliteInMemory sqlite = new();
        private readonly FakeSmtpDbContext db;

        public LegacyRelayServerMigrationTests()
        {
            db = new FakeSmtpDbContext(sqlite.ContextOptions);
        }

        public void Dispose()
        {
            db.Dispose();
            sqlite.Dispose();
        }

        private static RelayRule NewRule(string name, RelayRuleAction action, string host = null) => new()
        {
            Name = name,
            Action = action,
            Scope = RelayRuleScope.BOTH,
            TargetHost = host,
            TargetPort = host == null ? null : 2525,
            TargetTlsMode = host == null ? null : "None",
            ConditionExpression = "RECIPIENT_DOMAIN = \"a.test\"",
        };

        [Fact]
        public void RulesWithoutServer_GetTheFormerGlobalServerAndCredentials_OthersKeepTheirOwn()
        {
            db.RelayRules.AddRange(NewRule("settings server", RelayRuleAction.FORWARD), NewRule("redirect", RelayRuleAction.REDIRECT),
                NewRule("own", RelayRuleAction.FORWARD, "own.test"), NewRule("block", RelayRuleAction.BLOCK));
            db.SaveChanges();

            int changed = LegacyRelayServerMigration.Run(db, new RelayOptions
            {
                SmtpServer = "Smtp.Legacy.Test",
                SmtpPort = 587,
                TlsMode = MailKit.Security.SecureSocketOptions.StartTls,
                Login = "legacy-user",
                Password = "legacy-pass",
                SenderAddress = "Noreply@Legacy.Test",
            });

            changed.Should().Be(2);
            var rules = db.RelayRules.AsEnumerable().ToDictionary(r => r.Name);
            foreach (string name in new[] { "settings server", "redirect" })
            {
                rules[name].TargetHost.Should().Be("smtp.legacy.test");
                rules[name].TargetPort.Should().Be(587);
                rules[name].TargetTlsMode.Should().Be("StartTls");
                rules[name].TargetLogin.Should().Be("legacy-user");
                rules[name].TargetPassword.Should().Be("legacy-pass");
            }

            rules["own"].TargetHost.Should().Be("own.test");
            rules["own"].TargetLogin.Should().BeNull("a rule with its own server was connecting without authentication");
            rules["own"].SenderAddress.Should().Be("noreply@legacy.test", "the former sender address applied to every relayed message");
            rules["block"].TargetHost.Should().BeNull();
            rules["block"].SenderAddress.Should().BeNull();
        }

        [Fact]
        public void SecondRun_ChangesNothing()
        {
            db.RelayRules.Add(NewRule("settings server", RelayRuleAction.FORWARD));
            db.SaveChanges();
            var legacy = new RelayOptions { SmtpServer = "smtp.legacy.test" };

            LegacyRelayServerMigration.Run(db, legacy).Should().Be(1);
            db.RelayRules.Single().SenderAddress = null;
            db.SaveChanges();

            LegacyRelayServerMigration.Run(db, new RelayOptions { SmtpServer = "smtp.legacy.test", SenderAddress = "x@legacy.test" }).Should().Be(0);
            db.RelayRules.AsNoTracking().Single().SenderAddress.Should().BeNull();
        }

        [Fact]
        public void WithoutGlobalServer_RulesStayWithoutServer()
        {
            db.RelayRules.Add(NewRule("settings server", RelayRuleAction.FORWARD));
            db.SaveChanges();

            LegacyRelayServerMigration.Run(db, new RelayOptions()).Should().Be(0);
            db.RelayRules.Single().TargetHost.Should().BeNull();
        }
    }
}
