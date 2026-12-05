using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Zakres wiadomości użytkownika (<see cref="MessageAccessService"/>, etap 5c, ADR-005, ADR-006, ADR-022) na
    /// prawdziwym SQLite po migracjach: każdy typ reguły, OR/AND, braki danych, kopie per mailbox, tłumaczenie na SQL.
    /// </summary>
    public class MessageAccessServiceTests : IDisposable
    {
        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private static byte[] Mime(string from) => Encoding.UTF8.GetBytes(
            (from == null ? string.Empty : $"From: Someone <{from}>\r\n") + "Subject: Test\r\n\r\nBody\r\n");

        private sealed record Msg(
            string Subject,
            string EnvelopeFrom = "sender@sender.example",
            string HeaderFrom = "header@header.example",
            string[] Rcpt = null,
            string[] DeliveredTo = null,
            string Ip = "192.0.2.10",
            string Local = "10.0.0.1:2525",
            MessageAclDataSource Source = MessageAclDataSource.Smtp,
            bool EnvelopeKnown = true,
            bool EnvelopeUntrusted = false,
            bool ConnectionKnown = true,
            bool LocalKnown = true);

        private async Task Seed(params Msg[] messages)
        {
            await using var context = NewContext();
            foreach (Msg m in messages)
            {
                var message = new Message { Id = Guid.NewGuid(), Subject = m.Subject, ReceivedDate = DateTime.UtcNow };
                string[] rcpt = m.Rcpt ?? new[] { "alice@example.com" };
                IPEndPoint local = m.Local == null ? null : IPEndPoint.Parse(m.Local);
                MessageAclDataBuilder.Populate(message, new MessageAclInput
                {
                    Source = m.Source,
                    Data = Mime(m.HeaderFrom),
                    EnvelopeKnown = m.EnvelopeKnown,
                    EnvelopeUntrusted = m.EnvelopeUntrusted,
                    EnvelopeFrom = m.EnvelopeFrom,
                    EnvelopeRecipients = rcpt,
                    DeliveredTo = m.DeliveredTo ?? rcpt,
                    ConnectionKnown = m.ConnectionKnown,
                    ClientAddress = m.Ip == null ? null : IPAddress.Parse(m.Ip),
                    LocalEndpointKnown = m.LocalKnown,
                    LocalEndPoint = local,
                    AuthenticationKnown = true,
                });
                if (m.Source == MessageAclDataSource.Pending)
                {
                    message.AclDataSource = MessageAclDataSource.Pending;
                }

                context.Messages.Add(message);
            }

            await context.SaveChangesAsync();
        }

        private async Task<List<string>> Visible(AccessPrincipal principal)
        {
            await using var context = NewContext();
            var service = new MessageAccessService(context);
            return await service.ApplyScope(context.Messages, principal)
                .OrderBy(m => m.Subject)
                .Select(m => m.Subject)
                .ToListAsync();
        }

        private static AccessPrincipal UserWith(params (AccessRuleType Type, string Value)[] rules) =>
            AccessPrincipal.User(Guid.NewGuid(), rules.Select(r => new AccessRuleSnapshot(r.Type, r.Value)).ToArray());

        private async Task<Guid> CreateUser(int roleId = Role.UserId, bool enabled = true)
        {
            await using var context = NewContext();
            var user = new AppUser { UserName = "u" + Guid.NewGuid().ToString("N"), RoleId = roleId, IsEnabled = enabled };
            user.NormalizedUserName = AppUser.NormalizeUserName(user.UserName);
            context.AppUsers.Add(user);
            await context.SaveChangesAsync();
            return user.Id;
        }

        // --- Administrator, deny by default ---

        [Fact]
        public async Task Administrator_SeesEverything_IncludingPendingAndGaps()
        {
            await Seed(new Msg("a"), new Msg("b", Source: MessageAclDataSource.Pending), new Msg("c", EnvelopeKnown: false, ConnectionKnown: false));
            (await Visible(AccessPrincipal.Administrator(Guid.NewGuid()))).Should().Equal("a", "b", "c");
        }

        [Fact]
        public async Task UserWithoutRules_SeesNothing()
        {
            await Seed(new Msg("a"));
            (await Visible(AccessPrincipal.User(Guid.NewGuid()))).Should().BeEmpty();
            (await Visible(AccessPrincipal.User(Guid.NewGuid(), Array.Empty<AccessRuleGroupSnapshot>()))).Should().BeEmpty();
        }

        [Fact]
        public async Task NonePrincipalAndNull_SeeNothing()
        {
            await Seed(new Msg("a"));
            (await Visible(AccessPrincipal.None)).Should().BeEmpty();
            (await Visible(null)).Should().BeEmpty();
        }

        // --- Każdy typ reguły ---

        [Fact]
        public async Task RecipientEmail_MatchesEnvelopeRecipient_CaseInsensitiveViaNormalization()
        {
            await Seed(new Msg("to-alice", Rcpt: new[] { "Alice@Example.com", "bob@example.com" }), new Msg("to-carol", Rcpt: new[] { "carol@example.com" }));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "ALICE@EXAMPLE.COM")))).Should().Equal("to-alice");
        }

        [Fact]
        public async Task RecipientEmail_IdnRuleInPunycode_MatchesUnicodeRecipient()
        {
            await Seed(new Msg("idn", Rcpt: new[] { "user@xn--bcher-kva.example" }));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "user@bücher.example")))).Should().Equal("idn");
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "USER@XN--BCHER-KVA.EXAMPLE")))).Should().Equal("idn");
        }

        [Fact]
        public async Task RecipientEmail_HeaderToIsNotEnough()
        {
            // Odbiorca tylko w nagłówku/innym polu, nie w kopercie: brak dopasowania.
            await Seed(new Msg("m", HeaderFrom: "alice@example.com", Rcpt: new[] { "bob@example.com" }));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().BeEmpty();
        }

        [Fact]
        public async Task EnvelopeSender_MatchesOnlyEnvelope()
        {
            await Seed(new Msg("env", EnvelopeFrom: "App@Sender.example"), new Msg("hdr-only", EnvelopeFrom: "other@sender.example", HeaderFrom: "app@sender.example"));
            (await Visible(UserWith((AccessRuleType.ENVELOPE_SENDER, "app@sender.example")))).Should().Equal("env");
        }

        [Fact]
        public async Task EnvelopeSender_NullSenderIsNeverMatched()
        {
            await Seed(new Msg("bounce", EnvelopeFrom: ""));
            (await Visible(UserWith((AccessRuleType.ENVELOPE_SENDER, "sender@sender.example")))).Should().BeEmpty();
        }

        [Fact]
        public async Task HeaderFrom_MatchesOnlyHeader()
        {
            await Seed(new Msg("hdr", HeaderFrom: "News@Header.example"), new Msg("env-only", EnvelopeFrom: "news@header.example", HeaderFrom: "x@y.example"));
            (await Visible(UserWith((AccessRuleType.HEADER_FROM, "news@header.example")))).Should().Equal("hdr");
        }

        [Fact]
        public async Task SenderDomain_MatchesEnvelopeOrHeaderDomain()
        {
            await Seed(
                new Msg("env", EnvelopeFrom: "a@corp.example", HeaderFrom: "a@other.example"),
                new Msg("hdr", EnvelopeFrom: "a@other.example", HeaderFrom: "a@CORP.example"),
                new Msg("none", EnvelopeFrom: "a@other.example", HeaderFrom: "a@other.example"),
                new Msg("sub", EnvelopeFrom: "a@sub.corp.example", HeaderFrom: "a@sub.corp.example"));
            (await Visible(UserWith((AccessRuleType.SENDER_DOMAIN, "Corp.Example")))).Should().Equal("env", "hdr");
        }

        [Fact]
        public async Task SourceIp_MatchesExactAddress_IPv4MappedEquivalent()
        {
            await Seed(new Msg("v4", Ip: "::ffff:192.0.2.10"), new Msg("other", Ip: "192.0.2.11"), new Msg("v6", Ip: "2001:db8::10"));
            (await Visible(UserWith((AccessRuleType.SOURCE_IP, "192.0.2.10")))).Should().Equal("v4");
            (await Visible(UserWith((AccessRuleType.SOURCE_IP, "2001:DB8::10")))).Should().Equal("v6");
        }

        [Fact]
        public async Task SourceIpSubnet_MatchesRangeInSql()
        {
            await Seed(
                new Msg("in-low", Ip: "192.0.2.0"),
                new Msg("in-high", Ip: "::ffff:192.0.2.255"),
                new Msg("out-next", Ip: "192.0.3.0"),
                new Msg("out-prev", Ip: "192.0.1.255"),
                new Msg("v6", Ip: "2001:db8::1"),
                new Msg("no-ip", ConnectionKnown: false));
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "192.0.2.0/24")))).Should().Equal("in-high", "in-low");
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "2001:db8::/32")))).Should().Equal("v6");
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "0.0.0.0/0")))).Should().Equal("in-high", "in-low", "out-next", "out-prev");
        }

        [Fact]
        public async Task SmtpListener_MatchesPortOrAddressAndPort()
        {
            await Seed(new Msg("a-2525", Local: "10.0.0.1:2525"), new Msg("b-2525", Local: "10.0.0.2:2525"), new Msg("a-25", Local: "10.0.0.1:25"));
            (await Visible(UserWith((AccessRuleType.SMTP_LISTENER, "2525")))).Should().Equal("a-2525", "b-2525");
            (await Visible(UserWith((AccessRuleType.SMTP_LISTENER, "10.0.0.1:2525")))).Should().Equal("a-2525");
        }

        // --- OR, AND, grupy ---

        [Fact]
        public async Task RulesOfUser_AreCombinedWithOr()
        {
            await Seed(new Msg("r", Rcpt: new[] { "alice@example.com" }), new Msg("s", EnvelopeFrom: "app@x.example", Rcpt: new[] { "z@example.com" }), new Msg("none", Rcpt: new[] { "z@example.com" }));
            (await Visible(UserWith(
                (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"),
                (AccessRuleType.ENVELOPE_SENDER, "app@x.example")))).Should().Equal("r", "s");
        }

        [Fact]
        public async Task AndGroup_RequiresAllRules_AndIsNestedInsideOrRoot()
        {
            await Seed(
                new Msg("both", Rcpt: new[] { "alice@example.com" }, Local: "10.0.0.1:2525"),
                new Msg("rcpt-only", Rcpt: new[] { "alice@example.com" }, Local: "10.0.0.1:25"),
                new Msg("other", Rcpt: new[] { "bob@example.com" }, EnvelopeFrom: "app@x.example"));
            var and = new AccessRuleGroupSnapshot(AccessRuleGroupOperator.And,
                new[] { new AccessRuleSnapshot(AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"), new AccessRuleSnapshot(AccessRuleType.SMTP_LISTENER, "2525") },
                Array.Empty<AccessRuleGroupSnapshot>());
            var root = new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or,
                new[] { new AccessRuleSnapshot(AccessRuleType.ENVELOPE_SENDER, "app@x.example") }, new[] { and });
            (await Visible(AccessPrincipal.User(Guid.NewGuid(), new[] { root }))).Should().Equal("both", "other");
        }

        [Fact]
        public async Task EmptyAndGroup_AndAndWithInvalidRule_MatchNothing()
        {
            await Seed(new Msg("m"));
            var emptyAnd = new AccessRuleGroupSnapshot(AccessRuleGroupOperator.And, Array.Empty<AccessRuleSnapshot>(), Array.Empty<AccessRuleGroupSnapshot>());
            (await Visible(AccessPrincipal.User(Guid.NewGuid(), new[] { emptyAnd }))).Should().BeEmpty();

            var andWithInvalid = new AccessRuleGroupSnapshot(AccessRuleGroupOperator.And,
                new[] { new AccessRuleSnapshot(AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"), new AccessRuleSnapshot(AccessRuleType.SOURCE_IP, "garbage") },
                Array.Empty<AccessRuleGroupSnapshot>());
            (await Visible(AccessPrincipal.User(Guid.NewGuid(), new[] { andWithInvalid }))).Should().BeEmpty();
        }

        [Fact]
        public async Task InvalidRuleValue_MatchesNothing_OtherRulesStillWork()
        {
            await Seed(new Msg("m", Rcpt: new[] { "alice@example.com" }));
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.5/8")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.5/8"), (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().Equal("m");
        }

        // --- Braki danych (AclDataGaps) i Pending ---

        [Fact]
        public async Task ImportedMessage_EnvelopeRulesDoNotMatch_HeaderRulesDo()
        {
            await Seed(new Msg("imported", Source: MessageAclDataSource.Imported, EnvelopeUntrusted: true,
                EnvelopeFrom: "app@x.example", HeaderFrom: "app@x.example", Rcpt: new[] { "alice@example.com" }, ConnectionKnown: false, LocalKnown: false));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().BeEmpty("odbiorca z odtworzonej koperty jest oznaczony jako brak");
            (await Visible(UserWith((AccessRuleType.ENVELOPE_SENDER, "app@x.example")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.HEADER_FROM, "app@x.example")))).Should().Equal("imported");
            (await Visible(UserWith((AccessRuleType.SENDER_DOMAIN, "x.example")))).Should().Equal(new[] { "imported" }, "domena z nagłówka nadal pasuje");
        }

        [Fact]
        public async Task BackfilledMessage_WithoutLocalEndpointOrIp_IsNotMatchedByListenerOrIpRules()
        {
            await Seed(new Msg("legacy", Source: MessageAclDataSource.Backfilled, ConnectionKnown: false, LocalKnown: false));
            (await Visible(UserWith((AccessRuleType.SMTP_LISTENER, "2525")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.SOURCE_IP_SUBNET, "0.0.0.0/0")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().Equal("legacy");
        }

        [Fact]
        public async Task GapFlag_WinsEvenIfValueIsPresent()
        {
            await Seed(new Msg("m", Ip: "192.0.2.10", Local: "10.0.0.1:2525"));
            await using (var context = NewContext())
            {
                var message = await context.Messages.SingleAsync();
                message.AclDataGaps |= MessageAclDataGaps.ClientAddress | MessageAclDataGaps.LocalEndpoint | MessageAclDataGaps.HeaderFrom;
                await context.SaveChangesAsync();
            }

            (await Visible(UserWith((AccessRuleType.SOURCE_IP, "192.0.2.10")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.SMTP_LISTENER, "2525")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.HEADER_FROM, "header@header.example")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.SENDER_DOMAIN, "header.example")))).Should().BeEmpty();
            (await Visible(UserWith((AccessRuleType.SENDER_DOMAIN, "sender.example")))).Should().Equal("m");
        }

        [Fact]
        public async Task PendingMessage_IsInvisibleForUser()
        {
            await Seed(new Msg("pending", Source: MessageAclDataSource.Pending), new Msg("done"));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().Equal("done");
        }

        // --- Kopie per mailbox (ADR-008) ---

        [Fact]
        public async Task RecipientEmail_MatchesOnlyCopyDeliveredToThatRecipient()
        {
            string[] rcpt = { "alice@example.com", "bob@example.com" };
            await Seed(
                new Msg("copy-alice", Rcpt: rcpt, DeliveredTo: new[] { "alice@example.com" }),
                new Msg("copy-bob", Rcpt: rcpt, DeliveredTo: new[] { "bob@example.com" }));
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "alice@example.com")))).Should().Equal("copy-alice");
            (await Visible(UserWith((AccessRuleType.RECIPIENT_EMAIL, "bob@example.com")))).Should().Equal("copy-bob");
            (await Visible(UserWith((AccessRuleType.SENDER_DOMAIN, "sender.example")))).Should().Equal(new[] { "copy-alice", "copy-bob" }, "reguły nadawcy widzą każdą kopię");
        }

        // --- SQL ---

        [Fact]
        public async Task ScopeIsTranslatedToSql_WithExistsAndBlobRange_AndComposesWithPaging()
        {
            await Seed(Enumerable.Range(0, 30).Select(i => new Msg($"m{i:00}", Ip: $"192.0.2.{i}")).ToArray());
            await using var context = NewContext();
            var service = new MessageAccessService(context);
            var principal = UserWith(
                (AccessRuleType.RECIPIENT_EMAIL, "nobody@example.com"),
                (AccessRuleType.SOURCE_IP_SUBNET, "192.0.2.0/28"));

            IQueryable<Message> scoped = service.ApplyScope(context.Messages, principal);
            string sql = scoped.ToQueryString();
            sql.Should().Contain("EXISTS").And.Contain("\"ClientAddressBytes\" >=").And.Contain("\"ClientAddressBytes\" <=").And.Contain("\"AclDataGaps\"");

            (await scoped.CountAsync()).Should().Be(16);
            (await scoped.OrderBy(m => m.Subject).Skip(10).Take(10).Select(m => m.Subject).ToListAsync())
                .Should().Equal("m10", "m11", "m12", "m13", "m14", "m15");
        }

        [Fact]
        public void GetScopePredicate_ForAdministratorAndDeny_AreConstants()
        {
            var service = new MessageAccessService(null);
            var message = new Message();
            service.GetScopePredicate(AccessPrincipal.Administrator(Guid.NewGuid())).Compile()(message).Should().BeTrue();
            service.GetScopePredicate(AccessPrincipal.User(Guid.NewGuid())).Compile()(message).Should().BeFalse();
        }

        // --- Ładowanie principala z bazy ---

        [Fact]
        public async Task GetPrincipal_LoadsEnabledRulesAndGroups_FromDatabase()
        {
            await Seed(
                new Msg("r", Rcpt: new[] { "alice@example.com" }),
                new Msg("disabled-rule", Rcpt: new[] { "z@example.com" }, EnvelopeFrom: "disabled@x.example"),
                new Msg("disabled-group", Rcpt: new[] { "z@example.com" }, EnvelopeFrom: "dg@x.example"),
                new Msg("nested-and", Rcpt: new[] { "carol@example.com" }, Local: "10.0.0.1:2525"),
                new Msg("nested-and-miss", Rcpt: new[] { "carol@example.com" }, Local: "10.0.0.1:25"));
            Guid userId = await CreateUser();

            await using (var context = NewContext())
            {
                var root = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.Or };
                root.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = "alice@example.com" });
                root.Rules.Add(new AccessRule { Type = AccessRuleType.ENVELOPE_SENDER, Value = "disabled@x.example", IsEnabled = false });
                var disabledGroup = new AccessRuleGroup { UserId = userId, IsEnabled = false };
                disabledGroup.Rules.Add(new AccessRule { Type = AccessRuleType.ENVELOPE_SENDER, Value = "dg@x.example" });
                var nested = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.And };
                nested.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = "carol@example.com" });
                nested.Rules.Add(new AccessRule { Type = AccessRuleType.SMTP_LISTENER, Value = "2525" });
                root.ChildGroups.Add(disabledGroup);
                root.ChildGroups.Add(nested);
                context.AccessRuleGroups.Add(root);
                await context.SaveChangesAsync();

                var rows = await context.AccessRules.Select(r => r.Type).ToListAsync();
                rows.Should().HaveCount(5);
            }

            AccessPrincipal principal;
            await using (var context = NewContext())
            {
                principal = await new MessageAccessService(context).GetPrincipalAsync(userId);
            }

            principal.IsAdministrator.Should().BeFalse();
            principal.RootGroups.Should().ContainSingle();
            (await Visible(principal)).Should().Equal("nested-and", "r");
        }

        [Fact]
        public async Task GetPrincipal_AdministratorUnknownAndDisabled()
        {
            await Seed(new Msg("m"));
            Guid adminId = await CreateUser(Role.AdministratorId);
            Guid disabledId = await CreateUser(enabled: false);
            Guid userNoRules = await CreateUser();

            await using var context = NewContext();
            var service = new MessageAccessService(context);
            (await service.GetPrincipalAsync(adminId)).IsAdministrator.Should().BeTrue();
            (await service.GetPrincipalAsync(Guid.NewGuid())).Should().BeSameAs(AccessPrincipal.None);
            (await service.GetPrincipalAsync(disabledId)).Should().BeSameAs(AccessPrincipal.None);

            var noRules = await service.GetPrincipalAsync(userNoRules);
            noRules.UserId.Should().Be(userNoRules);
            noRules.RootGroups.Should().BeEmpty();
            (await Visible(noRules)).Should().BeEmpty();
            (await Visible(await service.GetPrincipalAsync(adminId))).Should().Equal("m");
        }

        [Fact]
        public async Task RulesOfOtherUser_DoNotLeak()
        {
            await Seed(new Msg("m", Rcpt: new[] { "alice@example.com" }));
            Guid alice = await CreateUser();
            Guid bob = await CreateUser();
            await using (var context = NewContext())
            {
                var group = new AccessRuleGroup { UserId = alice };
                group.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = "alice@example.com" });
                context.AccessRuleGroups.Add(group);
                await context.SaveChangesAsync();
            }

            await using var ctx = NewContext();
            var service = new MessageAccessService(ctx);
            (await Visible(await service.GetPrincipalAsync(alice))).Should().Equal("m");
            (await Visible(await service.GetPrincipalAsync(bob))).Should().BeEmpty();
        }

        // --- Schemat ---

        [Fact]
        public async Task DeletingUser_CascadesToGroupsAndRules()
        {
            Guid userId = await CreateUser();
            await using (var context = NewContext())
            {
                var root = new AccessRuleGroup { UserId = userId };
                root.Rules.Add(new AccessRule { Type = AccessRuleType.SENDER_DOMAIN, Value = "x.example" });
                var child = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.And };
                child.Rules.Add(new AccessRule { Type = AccessRuleType.SMTP_LISTENER, Value = "25" });
                root.ChildGroups.Add(child);
                context.AccessRuleGroups.Add(root);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                await context.AppUsers.Where(u => u.Id == userId).ExecuteDeleteAsync();
            }

            await using (var context = NewContext())
            {
                (await context.AccessRuleGroups.CountAsync()).Should().Be(0);
                (await context.AccessRules.CountAsync()).Should().Be(0);
            }
        }

        [Fact]
        public async Task RuleType_IsStoredAsText()
        {
            Guid userId = await CreateUser();
            await using (var context = NewContext())
            {
                var group = new AccessRuleGroup { UserId = userId };
                group.Rules.Add(new AccessRule { Type = AccessRuleType.SOURCE_IP_SUBNET, Value = "10.0.0.0/8" });
                context.AccessRuleGroups.Add(group);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                var types = await context.Database.SqlQueryRaw<string>("SELECT Type AS Value FROM AccessRules").ToListAsync();
                types.Should().Equal("SOURCE_IP_SUBNET");
            }
        }

        [Fact]
        public async Task Migration_DownAndUp_RemovesAndRecreatesTables()
        {
            await using (var context = NewContext())
            {
                var migrator = context.GetService<IMigrator>();
                await migrator.MigrateAsync("20261204070918_AddMessageAclFields");
                var tables = await context.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync();
                tables.Should().NotContain(new[] { "AccessRules", "AccessRuleGroups" });

                await migrator.MigrateAsync();
                tables = await context.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync();
                tables.Should().Contain(new[] { "AccessRules", "AccessRuleGroups" });
            }
        }
    }
}
