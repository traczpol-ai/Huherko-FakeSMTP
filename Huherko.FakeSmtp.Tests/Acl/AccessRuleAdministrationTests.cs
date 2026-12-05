using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 10a (ADR-027): API reguł dostępu dla administratora. Walidacja i normalizacja z nazwą pola, zamiana całego
    /// drzewa, kontrola wersji, podgląd „co widzi użytkownik” (zapisane i proponowane reguły) oraz działanie zmiany
    /// od następnego żądania bez restartu.
    /// </summary>
    public class AccessRuleAdministrationTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private AccessRuleAdministrationService NewService()
        {
            var context = world.NewContext();
            return new AccessRuleAdministrationService(context, new MessageAccessService(context));
        }

        private (AdminAccessRulesController Controller, INotificationsSender Sender) NewController(AppUser actor)
        {
            var sender = Substitute.For<INotificationsSender>();
            var controller = new AdminAccessRulesController(NewService(), sender)
            {
                ControllerContext = new ControllerContext { HttpContext = AclWorld.HttpContextFor(actor) },
            };
            return (controller, sender);
        }

        private static AccessRuleInput Rule(string type, string value, bool? enabled = null) =>
            new AccessRuleInput { Type = type, Value = value, IsEnabled = enabled };

        private static AccessRulesInput Rules(params AccessRuleInput[] rules) => new AccessRulesInput { Rules = rules.ToList() };

        private async Task<string[]> SubjectsSeenBy(AppUser user)
        {
            var page = await world.MessagesControllerFor(user).GetSummaries(null, pageSize: 50);
            return page.Results.Select(r => r.Subject).OrderBy(s => s).ToArray();
        }

        // --- Odczyt i zapis ---

        [Fact]
        public async Task Get_UserWithoutRules_IsEmptySimpleAndRulesApply()
        {
            var alice = world.CreateUser("alice");

            var view = await NewService().GetAsync(alice.Id);

            view.UserName.Should().Be("alice");
            view.Role.Should().Be(Role.UserName);
            view.RulesApply.Should().BeTrue();
            view.IsSimple.Should().BeTrue();
            view.Groups.Should().BeEmpty();
            view.Version.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public async Task Get_UnknownUser_IsNull()
        {
            (await NewService().GetAsync(Guid.NewGuid())).Should().BeNull();
        }

        [Fact]
        public async Task Replace_WithRulesList_CreatesOneOrGroup_WithNormalizedValues()
        {
            var alice = world.CreateUser("alice");

            var result = await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(
                Rule("recipient_email", "  <Alice@EXAMPLE.com> "),
                Rule("SENDER_DOMAIN", "@Example.ORG"),
                Rule("SOURCE_IP", "::ffff:10.0.0.5"),
                Rule("SOURCE_IP_SUBNET", "10.1.0.0/16", enabled: false),
                Rule("SMTP_LISTENER", "2525"),
                Rule("HEADER_FROM", "boss@xn--bcher-kva.example")));

            result.Succeeded.Should().BeTrue();
            var group = result.Rules.Groups.Should().ContainSingle().Subject;
            group.Operator.Should().Be("OR");
            group.IsEnabled.Should().BeTrue();
            group.Rules.Select(r => (r.Type, r.Value, r.IsEnabled)).Should().Equal(
                ("RECIPIENT_EMAIL", "alice@example.com", true),
                ("SENDER_DOMAIN", "example.org", true),
                ("SOURCE_IP", "10.0.0.5", true),
                ("SOURCE_IP_SUBNET", "10.1.0.0/16", false),
                ("SMTP_LISTENER", "2525", true),
                ("HEADER_FROM", "boss@bücher.example", true));
            result.Rules.IsSimple.Should().BeTrue();

            (await NewService().GetAsync(alice.Id)).Groups.Single().Rules.Should().HaveCount(6, "zapis trafił do bazy");
        }

        [Fact]
        public async Task Replace_ReplacesWholeTree_AndEmptyListRemovesAllRules()
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "old@example.com"));
            world.AddRule(alice.Id, AccessRuleType.SENDER_DOMAIN, "old.example");

            var replaced = await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", "new@example.com")));
            replaced.Rules.Groups.Should().ContainSingle().Which.Rules.Should().ContainSingle().Which.Value.Should().Be("new@example.com");

            var cleared = await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules());
            cleared.Succeeded.Should().BeTrue();
            cleared.Rules.Groups.Should().BeEmpty();

            await using var db = world.NewContext();
            (await db.AccessRuleGroups.CountAsync(g => g.UserId == alice.Id)).Should().Be(0);
            (await db.AccessRules.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task Replace_WithNestedGroups_KeepsStructure_AndIsNotSimple()
        {
            var alice = world.CreateUser("alice");
            var input = new AccessRulesInput
            {
                Groups = new List<AccessRuleGroupInput>
                {
                    new()
                    {
                        Operator = "and",
                        Rules = new List<AccessRuleInput> { Rule("SENDER_DOMAIN", "example.com") },
                        Groups = new List<AccessRuleGroupInput>
                        {
                            new() { Operator = "OR", Rules = new List<AccessRuleInput> { Rule("SOURCE_IP", "10.0.0.1"), Rule("SOURCE_IP", "10.0.0.2") } },
                        },
                    },
                    new() { IsEnabled = false, Rules = new List<AccessRuleInput> { Rule("RECIPIENT_EMAIL", "x@example.com") } },
                },
            };

            var result = await NewService().ReplaceAsync(Guid.Empty, alice.Id, input);

            result.Succeeded.Should().BeTrue();
            result.Rules.IsSimple.Should().BeFalse();
            result.Rules.Groups.Should().HaveCount(2);
            result.Rules.Groups[0].Operator.Should().Be("AND");
            result.Rules.Groups[0].Groups.Should().ContainSingle().Which.Rules.Should().HaveCount(2);
            result.Rules.Groups[1].IsEnabled.Should().BeFalse();

            // Ponowny zapis struktury z grupami podrzędnymi usuwa starą bez błędu klucza obcego.
            (await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("SOURCE_IP", "10.0.0.3")))).Succeeded.Should().BeTrue();
            await using var db = world.NewContext();
            (await db.AccessRuleGroups.CountAsync()).Should().Be(1);
        }

        // --- Walidacja ---

        [Theory]
        [InlineData("RECIPIENT_EMAIL", "not-an-address", "rules[0].value")]
        [InlineData("RECIPIENT_EMAIL", "", "rules[0].value")]
        [InlineData("RECIPIENT_EMAIL", "a@example.com, b@example.com", "rules[0].value")]
        [InlineData("SOURCE_IP", "10.0.0.0/8", "rules[0].value")]
        [InlineData("SOURCE_IP_SUBNET", "192.168.1.77/24", "rules[0].value")]
        [InlineData("SMTP_LISTENER", "70000", "rules[0].value")]
        [InlineData("SENDER_DOMAIN", "user@example.com", "rules[0].value")]
        [InlineData("WILDCARD", "x", "rules[0].type")]
        [InlineData("1", "alice@example.com", "rules[0].type")]
        [InlineData(null, "alice@example.com", "rules[0].type")]
        public async Task Replace_InvalidRule_Returns400WithFieldName_AndChangesNothing(string type, string value, string field)
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            var (controller, sender) = NewController(world.CreateUser("admin", Role.AdministratorId));

            var response = await controller.Replace(alice.Id, Rules(Rule(type, value)));

            var bad = response.Should().BeOfType<BadRequestObjectResult>().Subject;
            var problem = bad.Value.Should().BeOfType<ValidationProblemDetails>().Subject;
            problem.Errors.Keys.Should().Equal(field);
            problem.Errors[field].Should().NotBeEmpty();
            (await NewService().GetAsync(alice.Id)).Groups.Single().Rules.Single().Value.Should().Be("alice@example.com");
            await sender.DidNotReceive().OnUserScopeChanged(Arg.Any<Guid>());
        }

        [Fact]
        public async Task Replace_SubnetWithHostBits_SuggestsNetwork()
        {
            var alice = world.CreateUser("alice");
            var result = await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("SOURCE_IP", "10.0.0.1"), Rule("SOURCE_IP_SUBNET", "192.168.1.77/24")));

            result.Outcome.Should().Be(AccessRulesOutcome.Invalid);
            result.Errors["rules[1].value"].Single().Should().Contain("192.168.1.0/24");
        }

        [Fact]
        public async Task Replace_ReportsEveryInvalidField_InNestedGroups()
        {
            var alice = world.CreateUser("alice");
            var input = new AccessRulesInput
            {
                Groups = new List<AccessRuleGroupInput>
                {
                    new()
                    {
                        Operator = "XOR",
                        Rules = new List<AccessRuleInput> { Rule("RECIPIENT_EMAIL", "ok@example.com"), Rule("RECIPIENT_EMAIL", "OK@example.com") },
                        Groups = new List<AccessRuleGroupInput> { new() { Rules = new List<AccessRuleInput> { Rule("SOURCE_IP", "x") } } },
                    },
                },
            };

            var result = await NewService().ReplaceAsync(Guid.Empty, alice.Id, input);

            result.Errors.Keys.Should().BeEquivalentTo("groups[0].operator", "groups[0].rules[1].value", "groups[0].groups[0].rules[0].value");
        }

        [Fact]
        public async Task Replace_RulesAndGroupsTogether_OrTooManyRules_OrTooDeep_IsRejected()
        {
            var alice = world.CreateUser("alice");
            var service = NewService();

            (await service.ReplaceAsync(Guid.Empty, alice.Id, new AccessRulesInput { Rules = new(), Groups = new() }))
                .Errors.Keys.Should().Contain("rules");

            var many = Enumerable.Range(0, AccessRuleAdministrationService.MaxRules + 1)
                .Select(i => Rule("RECIPIENT_EMAIL", $"u{i}@example.com")).ToArray();
            (await service.ReplaceAsync(Guid.Empty, alice.Id, Rules(many))).Errors.Keys.Should().Contain("rules");

            AccessRuleGroupInput deep = new() { Rules = new List<AccessRuleInput> { Rule("SOURCE_IP", "10.0.0.1") } };
            for (int i = 0; i < AccessRuleAdministrationService.MaxDepth; i++)
            {
                deep = new AccessRuleGroupInput { Groups = new List<AccessRuleGroupInput> { deep } };
            }

            (await service.ReplaceAsync(Guid.Empty, alice.Id, new AccessRulesInput { Groups = new() { deep } }))
                .Outcome.Should().Be(AccessRulesOutcome.Invalid);

            (await service.ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", new string('a', 2000) + "@example.com"))))
                .Errors.Keys.Should().Equal("rules[0].value");
        }

        [Fact]
        public async Task Replace_UnknownUser_IsNotFound()
        {
            var (controller, _) = NewController(world.CreateUser("admin", Role.AdministratorId));
            (await controller.Replace(Guid.NewGuid(), Rules(Rule("SOURCE_IP", "10.0.0.1")))).Should().BeOfType<NotFoundObjectResult>();
            (await controller.Get(Guid.NewGuid())).Result.Should().BeOfType<NotFoundObjectResult>();
            (await controller.Preview(Guid.NewGuid())).Should().BeOfType<NotFoundObjectResult>();
        }

        [Fact]
        public async Task Replace_WithStaleVersion_Is409_AndKeepsOtherAdminsChange()
        {
            var alice = world.CreateUser("alice");
            var (controller, _) = NewController(world.CreateUser("admin", Role.AdministratorId));
            string version = (await NewService().GetAsync(alice.Id)).Version;

            var first = Rules(Rule("RECIPIENT_EMAIL", "first@example.com"));
            first.ExpectedVersion = version;
            (await controller.Replace(alice.Id, first)).Should().BeOfType<OkObjectResult>();

            var second = Rules(Rule("RECIPIENT_EMAIL", "second@example.com"));
            second.ExpectedVersion = version;
            var conflict = (await controller.Replace(alice.Id, second)).Should().BeOfType<ConflictObjectResult>().Subject;
            conflict.Value.Should().BeOfType<ValidationProblemDetails>().Which.Errors.Keys.Should().Equal("expectedVersion");

            (await NewService().GetAsync(alice.Id)).Groups.Single().Rules.Single().Value.Should().Be("first@example.com");
        }

        [Fact]
        public async Task Replace_NotifiesOnlyTheAffectedUser()
        {
            var alice = world.CreateUser("alice");
            var (controller, sender) = NewController(world.CreateUser("admin", Role.AdministratorId));

            var ok = (await controller.Replace(alice.Id, Rules(Rule("RECIPIENT_EMAIL", "alice@example.com")))).Should().BeOfType<OkObjectResult>().Subject;

            ok.Value.Should().BeOfType<AccessRulesView>().Which.Groups.Should().ContainSingle();
            await sender.Received(1).OnUserScopeChanged(alice.Id);
            await sender.DidNotReceive().OnAllMessagesChanged();
        }

        [Fact]
        public void Controller_IsAdminOnly_FromBrowserSession()
        {
            typeof(AdminAccessRulesController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
                .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single().Policy.Should().Be(AppAuth.InteractiveAdminPolicy);
        }

        // --- Zmiana działa od następnego żądania ---

        [Fact]
        public async Task RuleChange_TakesEffectOnNextWebRequest_WithoutRestart()
        {
            var alice = world.CreateUser("alice");
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });

            (await SubjectsSeenBy(alice)).Should().BeEmpty("bez reguł użytkownik nie widzi niczego");

            await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", "alice@example.com")));
            (await SubjectsSeenBy(alice)).Should().Equal("for-alice");

            await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", "alice@example.com"), Rule("RECIPIENT_EMAIL", "bob@example.com", enabled: false)));
            (await SubjectsSeenBy(alice)).Should().Equal(new[] { "for-alice" }, "wyłączona reguła nie działa");

            await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", "bob@example.com")));
            (await SubjectsSeenBy(alice)).Should().Equal("for-bob");
        }

        // --- Podgląd ---

        [Fact]
        public async Task Preview_Saved_CountsScope_AndListsRecentMessages()
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            await world.AddMessage(new TestMessageSpec { Subject = "a1", Recipients = new[] { "alice@example.com" }, ReceivedDate = new DateTime(2026, 1, 1) });
            await world.AddMessage(new TestMessageSpec { Subject = "a2", Recipients = new[] { "alice@example.com" }, ReceivedDate = new DateTime(2026, 1, 2), IsUnread = false });
            await world.AddMessage(new TestMessageSpec { Subject = "a3", Recipients = new[] { "alice@example.com" }, Mailbox = "Other" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });

            var preview = (await NewService().PreviewAsync(alice.Id, null)).Preview;

            preview.Access.Should().Be("Rules");
            preview.AccountEnabled.Should().BeTrue();
            preview.Total.Should().Be(3);
            preview.Unread.Should().Be(2);
            preview.Mailboxes.Select(m => (m.Name, m.Total)).Should().Equal(("Default", 2), ("Other", 1));
            preview.Recent.Select(m => m.Subject).Should().NotContain("for-bob").And.HaveCount(3);
            preview.Recent.Select(m => m.Subject).Take(2).Should().ContainInOrder("a3", "a2");
        }

        [Fact]
        public async Task Preview_Proposed_DoesNotSave_AndHonoursDisabledRules()
        {
            var alice = world.CreateUser("alice");
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });

            var preview = (await NewService().PreviewAsync(alice.Id, Rules(
                Rule("RECIPIENT_EMAIL", "alice@example.com"), Rule("RECIPIENT_EMAIL", "bob@example.com", enabled: false)))).Preview;

            preview.Total.Should().Be(1);
            preview.Recent.Single().Subject.Should().Be("for-alice");
            (await NewService().GetAsync(alice.Id)).Groups.Should().BeEmpty();
            (await NewService().PreviewAsync(alice.Id, null)).Preview.Access.Should().Be("None");

            var invalid = await NewService().PreviewAsync(alice.Id, Rules(Rule("SOURCE_IP", "nope")));
            invalid.Errors.Keys.Should().Equal("rules[0].value");
        }

        [Fact]
        public async Task Preview_AdministratorSeesAll_DisabledUserSeesNothing()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var disabled = world.CreateUser("dave", enabled: false, rules: (AccessRuleType.RECIPIENT_EMAIL, "dave@example.com"));
            await world.AddMessage("for-dave", new[] { "dave@example.com" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });

            var adminPreview = (await NewService().PreviewAsync(admin.Id, Rules())).Preview;
            adminPreview.Access.Should().Be("All");
            adminPreview.Total.Should().Be(2);
            (await NewService().GetAsync(admin.Id)).RulesApply.Should().BeFalse();

            var disabledPreview = (await NewService().PreviewAsync(disabled.Id, null)).Preview;
            disabledPreview.Access.Should().Be("None");
            disabledPreview.AccountEnabled.Should().BeFalse();
            disabledPreview.Total.Should().Be(0);
            (await NewService().PreviewAsync(disabled.Id, Rules(Rule("RECIPIENT_EMAIL", "dave@example.com")))).Preview.Total.Should().Be(0);
        }

        // --- Lista użytkowników ---

        [Fact]
        public async Task UserList_ShowsEnabledRuleCount()
        {
            var alice = world.CreateUser("alice", rules: new[] { (AccessRuleType.RECIPIENT_EMAIL, "a@example.com"), (AccessRuleType.SOURCE_IP, "10.0.0.1") });
            world.CreateUser("bob");
            await NewService().ReplaceAsync(Guid.Empty, alice.Id, Rules(Rule("RECIPIENT_EMAIL", "a@example.com"), Rule("SOURCE_IP", "10.0.0.1"), Rule("SOURCE_IP", "10.0.0.2", enabled: false)));

            await using var context = world.NewContext();
            var users = await new UserAdministrationService(context, new AppPasswordHasher(), new PasswordPolicy(), TimeProvider.System).ListAsync();

            users.Single(u => u.UserName == "alice").AccessRuleCount.Should().Be(2);
            users.Single(u => u.UserName == "bob").AccessRuleCount.Should().Be(0);
        }
    }
}
