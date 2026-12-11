using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-056: reguły dostępu przypisane do grup użytkowników.</summary>
    public class GroupAccessRulesTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private AccessRuleAdministrationService Rules()
        {
            var c = world.NewContext();
            return new AccessRuleAdministrationService(c, new MessageAccessService(c));
        }

        private async Task<long> CreateGroup(string name, bool enabled = true, params Guid[] members)
        {
            var result = await new UserGroupAdministrationService(world.NewContext())
                .CreateAsync(Guid.Empty, new UserGroupCommand { Name = name, IsEnabled = enabled, MemberIds = members });
            result.Succeeded.Should().BeTrue();
            return result.Group.Id;
        }

        private Task<AccessRulesResult> SetGroupRule(long groupId, string type, string value) =>
            Rules().ReplaceForGroupAsync(Guid.Empty, groupId, new AccessRulesInput { Rules = new List<AccessRuleInput> { new() { Type = type, Value = value } } });

        private async Task<string[]> Seen(AppUser user)
        {
            var page = await world.MessagesControllerFor(user).GetSummaries(null, pageSize: 50);
            return page.Results.Select(r => r.Subject).OrderBy(s => s).ToArray();
        }

        [Fact]
        public async Task GroupRules_ApplyToMembersOnly_AndUnionWithOwnRules()
        {
            var member = world.CreateUser("member");
            var other = world.CreateUser("other");
            var both = world.CreateUser("both", rules: (AccessRuleType.RECIPIENT_EMAIL, "own@x.test"));
            await world.AddMessage("shared", new[] { "team@x.test" });
            await world.AddMessage("own", new[] { "own@x.test" });

            long group = await CreateGroup("Team", true, member.Id, both.Id);
            (await SetGroupRule(group, "RECIPIENT_EMAIL", "team@x.test")).Succeeded.Should().BeTrue();

            (await Seen(member)).Should().Equal("shared");
            (await Seen(both)).Should().Equal("own", "shared");
            (await Seen(other)).Should().BeEmpty();
        }

        [Fact]
        public async Task DisabledGroup_GrantsNoScope_AndRemovedMemberLosesIt()
        {
            var member = world.CreateUser("member");
            await world.AddMessage("shared", new[] { "team@x.test" });
            long group = await CreateGroup("Team", false, member.Id);
            await SetGroupRule(group, "RECIPIENT_EMAIL", "team@x.test");
            (await Seen(member)).Should().BeEmpty("a disabled group grants nothing");

            await new UserGroupAdministrationService(world.NewContext()).UpdateAsync(Guid.Empty, group, new UserGroupCommand { IsEnabled = true });
            (await Seen(member)).Should().Equal("shared");

            await new UserGroupAdministrationService(world.NewContext()).UpdateAsync(Guid.Empty, group, new UserGroupCommand { MemberIds = new Guid[0] });
            (await Seen(member)).Should().BeEmpty();
        }

        [Fact]
        public async Task GroupRules_SupportNestedExpressionsAndObjectGroups()
        {
            var member = world.CreateUser("member");
            await world.AddMessage(new TestMessageSpec { Subject = "match", Recipients = new[] { "a@x.test" }, ClientIp = "10.1.1.1" });
            await world.AddMessage(new TestMessageSpec { Subject = "wrong-ip", Recipients = new[] { "a@x.test" }, ClientIp = "172.16.0.1" });
            await new AclObjectAdministrationService(world.NewContext())
                .CreateAsync(Guid.Empty, new AclObjectCommand { Name = "Lan", Kind = "Ip", Entries = new[] { "10.0.0.0/8" } });
            long group = await CreateGroup("Team", true, member.Id);

            var parsed = AccessExpression.Parse("RECIPIENT_EMAIL = a@x.test AND SOURCE_IP = $lan");
            var result = await Rules().ReplaceForGroupAsync(Guid.Empty, group, AccessExpressionConverter.ToInput(parsed.Root));
            result.Succeeded.Should().BeTrue(string.Join(";", result.Errors.SelectMany(e => e.Value)));
            (await Seen(member)).Should().Equal("match");
        }

        [Fact]
        public async Task ReplaceForGroup_ValidatesVersionAndMissingGroup()
        {
            long group = await CreateGroup("Team");
            (await Rules().ReplaceForGroupAsync(Guid.Empty, 9999, new AccessRulesInput { Rules = new List<AccessRuleInput>() })).Outcome.Should().Be(AccessRulesOutcome.NotFound);
            (await SetGroupRule(group, "RECIPIENT_EMAIL", "not-an-address")).Outcome.Should().Be(AccessRulesOutcome.Invalid);

            var first = await SetGroupRule(group, "RECIPIENT_EMAIL", "a@x.test");
            var stale = await Rules().ReplaceForGroupAsync(Guid.Empty, group, new AccessRulesInput { ExpectedVersion = "stale", Rules = new List<AccessRuleInput>() });
            stale.Outcome.Should().Be(AccessRulesOutcome.Conflict);
            (await Rules().GetForGroupAsync(group)).Groups.Single().Rules.Single().Value.Should().Be("a@x.test");
            first.Rules.Role.Should().Be("Group");
        }

        [Fact]
        public async Task DeletingGroup_RemovesItsRules_ButNotUserRules()
        {
            var member = world.CreateUser("member", rules: (AccessRuleType.RECIPIENT_EMAIL, "own@x.test"));
            long group = await CreateGroup("Team", true, member.Id);
            await SetGroupRule(group, "RECIPIENT_EMAIL", "team@x.test");

            (await new UserGroupAdministrationService(world.NewContext()).DeleteAsync(Guid.Empty, group)).Succeeded.Should().BeTrue();

            await using var context = world.NewContext();
            (await context.AccessRuleGroups.CountAsync(g => g.UserGroupId != null)).Should().Be(0);
            (await context.AccessRuleGroups.CountAsync(g => g.UserId == member.Id)).Should().Be(1);
            (await context.AccessRules.CountAsync()).Should().Be(1);
        }

        [Fact]
        public async Task UserList_CountsGroupRules()
        {
            var member = world.CreateUser("member");
            long group = await CreateGroup("Team", true, member.Id);
            await SetGroupRule(group, "RECIPIENT_EMAIL", "team@x.test");

            await using var context = world.NewContext();
            var service = new UserAdministrationService(context, new AppPasswordHasher(), new PasswordPolicy());
            (await service.GetAsync(member.Id)).AccessRuleCount.Should().Be(1);
            (await service.ListAsync()).Single(u => u.UserName == "member").AccessRuleCount.Should().Be(1);
        }

        [Fact]
        public async Task Owner_IsExactlyOneOfUserOrGroup()
        {
            var user = world.CreateUser("u");
            long group = await CreateGroup("Team");
            await using var context = world.NewContext();

            context.AccessRuleGroups.Add(new AccessRuleGroup { UserId = null, UserGroupId = null });
            await FluentActions.Awaiting(() => context.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();

            await using var context2 = world.NewContext();
            context2.AccessRuleGroups.Add(new AccessRuleGroup { UserId = user.Id, UserGroupId = group });
            await FluentActions.Awaiting(() => context2.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
        }
    }

    /// <summary>Migracja ADR-056 (zmiana UserId na opcjonalne = przebudowa tabeli w SQLite) zachowuje dane w obu kierunkach.</summary>
    public class GroupAccessRulesMigrationTests : IDisposable
    {
        private const string PreviousMigration = "20261211150000_AddAclObjectGroups";
        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        [Fact]
        public async Task DownThenUp_KeepsUserRules_AndDropsOnlyGroupRules()
        {
            Guid userId;
            await using (var context = new FakeSmtpDbContext(db.ContextOptions))
            {
                var user = new AppUser { UserName = "jan", NormalizedUserName = "JAN", RoleId = Role.UserId, IsEnabled = true };
                var group = new UserGroup { Name = "Team", NormalizedName = "TEAM" };
                context.AppUsers.Add(user);
                context.UserGroups.Add(group);
                var own = new AccessRuleGroup { User = user, Operator = AccessRuleGroupOperator.Or };
                own.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = "own@x.test" });
                var child = new AccessRuleGroup { User = user, ParentGroup = own, Operator = AccessRuleGroupOperator.And };
                child.Rules.Add(new AccessRule { Type = AccessRuleType.SOURCE_IP, Value = "10.0.0.1" });
                var teamRules = new AccessRuleGroup { UserGroup = group };
                teamRules.Rules.Add(new AccessRule { Type = AccessRuleType.SENDER_DOMAIN, Value = "x.test" });
                context.AccessRuleGroups.AddRange(own, child, teamRules);
                await context.SaveChangesAsync();
                userId = user.Id;

                var migrator = context.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);
                (await context.Database.GetAppliedMigrationsAsync()).Last().Should().Be(PreviousMigration);

                // Po Down: reguły użytkownika (z grupą podrzędną) są, reguły grupy zniknęły.
                (await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM \"AccessRuleGroups\"").SingleAsync()).Should().Be(2);
                (await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM \"AccessRules\"").SingleAsync()).Should().Be(2);

                await context.Database.MigrateAsync();
            }

            await using (var context = new FakeSmtpDbContext(db.ContextOptions))
            {
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
                (await context.AccessRuleGroups.CountAsync(g => g.UserId == userId)).Should().Be(2);
                (await context.AccessRuleGroups.SingleAsync(g => g.Operator == AccessRuleGroupOperator.And)).ParentGroupId.Should().NotBeNull();
                (await context.AccessRules.CountAsync()).Should().Be(2);

                // Kaskada użytkownika nadal działa po przebudowie tabeli.
                context.AppUsers.Remove(await context.AppUsers.SingleAsync(u => u.Id == userId));
                await context.SaveChangesAsync();
                (await context.AccessRuleGroups.CountAsync()).Should().Be(0);
                (await context.AccessRules.CountAsync()).Should().Be(0);
            }
        }
    }
}
