using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.MailRules;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-060: reguły poczty per użytkownik (dopasowanie, wykonanie, priorytety, uprawnienia, izolacja A/B).</summary>
    public class UserMailRuleTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;

        public void Dispose() => world.Dispose();

        private void Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
        }

        private static MailRuleInput Rule(string name, string field, string op, string value, params MailRuleAction[] actions) => new()
        {
            Name = name,
            Conditions = new List<MailRuleCondition> { new() { Field = field, Operator = op, Value = value } },
            Actions = actions.ToList(),
        };

        private static MailRuleAction Act(string type, string folder = null, string category = null) => new() { Type = type, Folder = folder, Category = category };

        private async Task<Guid> Create(AppUser user, MailRuleInput input)
        {
            var result = await world.MailRulesFor().CreateAsync(user.Id, input);
            result.Errors.Should().BeEmpty();
            result.Succeeded.Should().BeTrue();
            return result.Rule.Id;
        }

        private async Task CreateFolder(AppUser user, string name) =>
            (await world.MailFoldersControllerFor(user).Create(new Huherko.FakeSmtp.Controllers.MailFoldersController.FolderRequest { Name = name }))
                .Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>();

        [Fact]
        public void Matcher_ChecksSenderDomainSubjectBodyAndRecipients_CaseInsensitively()
        {
            var facts = MailRuleFacts.From("Jan Kowalski <Jan@Firma.Example>", "Anna <anna@x.example>, team@example.com", null, "Faktura 2026", "Proszę o płatność");
            bool M(string field, string op, string value) => MailRuleMatcher.Matches(new MailRuleCondition { Field = field, Operator = op, Value = value }, facts);

            M("Sender", "Equals", "jan@firma.example").Should().BeTrue();
            M("Sender", "Contains", "kowalski").Should().BeTrue("dopasowanie obejmuje też nazwę wyświetlaną");
            M("SenderDomain", "Equals", "@FIRMA.example").Should().BeTrue();
            M("SenderDomain", "EndsWith", "other.example").Should().BeFalse();
            M("Recipient", "Equals", "team@example.com").Should().BeTrue();
            M("Subject", "StartsWith", "faktura").Should().BeTrue();
            M("Body", "Contains", "PŁATNOŚĆ").Should().BeTrue();
            M("Body", "Contains", "brak").Should().BeFalse();
            M("Nope", "Contains", "x").Should().BeFalse();
        }

        [Fact]
        public void Matcher_AllVersusAny()
        {
            var facts = MailRuleFacts.From("a@b.example", "t@x.example", null, "Hello", "body");
            var yes = new MailRuleCondition { Field = "Subject", Operator = "Contains", Value = "hello" };
            var no = new MailRuleCondition { Field = "Subject", Operator = "Contains", Value = "bye" };

            MailRuleMatcher.Matches(new[] { yes, no }, true, facts).Should().BeFalse();
            MailRuleMatcher.Matches(new[] { yes, no }, false, facts).Should().BeTrue();
            MailRuleMatcher.Matches(Array.Empty<MailRuleCondition>(), false, facts).Should().BeFalse();
        }

        [Fact]
        public async Task Rule_MovesNewMessage_OnlyInOwnersView()
        {
            Seed();
            await CreateFolder(alice, "Faktury");
            await Create(alice, Rule("Faktury", "Subject", "Contains", "faktura", Act("MoveToFolder", "Faktury")));

            Guid invoice = await world.AddMessage("Faktura 1", new[] { "team@example.com" });
            Guid other = await world.AddMessage("Hello", new[] { "team@example.com" });
            (await world.MailRulesFor().ApplyToNewMessageAsync(invoice)).Should().Be(1);
            await world.MailRulesFor().ApplyToNewMessageAsync(other);

            (await world.FoldersOf(invoice, alice)).Should().Equal("Faktury");
            (await world.FoldersOf(invoice, bob)).Should().Equal(new[] { "Inbox" }, "reguły A nie dotyczą widoku B");
            (await world.FoldersOf(other, alice)).Should().Equal("Inbox");
        }

        [Fact]
        public async Task Rule_MarksReadImportantAndCategory_ForOwnerOnly()
        {
            Seed();
            await Create(alice, Rule("Ważne", "SenderDomain", "Equals", "sender.example", Act("MarkRead"), Act("MarkImportant"), Act("SetCategory", category: "Praca")));
            Guid id = await world.AddMessage("Cześć", new[] { "team@example.com" });
            await world.MailRulesFor().ApplyToNewMessageAsync(id);

            world.IsUnreadFor(id, alice).Should().BeFalse();
            var state = world.StateOf(alice.Id, id);
            state.IsImportant.Should().BeTrue();
            state.Categories.Should().Be("Praca");
            world.IsUnreadFor(id, bob).Should().BeTrue();
            world.StateOf(bob.Id, id).Should().BeNull();
        }

        [Fact]
        public async Task DeleteAction_TrashesOnlyForOwner_AndNeverTwice()
        {
            Seed();
            var rule = await Create(alice, Rule("Spam", "Subject", "Contains", "promocja", Act("DeleteFromMyMailbox")));
            Guid id = await world.AddMessage("Promocja!", new[] { "team@example.com" });
            await world.MailRulesFor().ApplyToNewMessageAsync(id);
            (await world.FoldersOf(id, alice)).Should().Equal("Deleted Items");
            (await world.FoldersOf(id, bob)).Should().Equal("Inbox");

            // Ponowne uruchomienie reguły na istniejących wiadomościach nie usuwa wiadomości z widoku (drugie usunięcie).
            var run = await world.MailRulesFor().RunAsync(alice.Id, rule);
            run.Succeeded().Should().BeTrue();
            (await world.FoldersOf(id, alice)).Should().Equal("Deleted Items");
            world.IsRemovedFor(alice.Id, id).Should().BeFalse();
        }

        [Fact]
        public async Task Priority_StopProcessing_AndDisabled()
        {
            Seed();
            await CreateFolder(alice, "Pierwszy");
            await CreateFolder(alice, "Drugi");
            var first = Rule("first", "Subject", "Contains", "x", Act("MoveToFolder", "Pierwszy"));
            first.Priority = 0;
            first.StopProcessing = true;
            var second = Rule("second", "Subject", "Contains", "x", Act("MoveToFolder", "Drugi"));
            second.Priority = 1;
            await Create(alice, second);
            Guid firstId = await Create(alice, first);

            Guid a = await world.AddMessage("x1", new[] { "team@example.com" });
            await world.MailRulesFor().ApplyToNewMessageAsync(a);
            (await world.FoldersOf(a, alice)).Should().Equal(new[] { "Pierwszy" }, "reguła z mniejszym priorytetem wygrywa, a zatrzymanie pomija kolejne");

            first.IsEnabled = false;
            (await world.MailRulesFor().UpdateAsync(alice.Id, firstId, first)).Succeeded.Should().BeTrue();
            Guid b = await world.AddMessage("x2", new[] { "team@example.com" });
            await world.MailRulesFor().ApplyToNewMessageAsync(b);
            (await world.FoldersOf(b, alice)).Should().Equal(new[] { "Drugi" }, "wyłączona reguła nie działa");
        }

        [Fact]
        public async Task Rule_DoesNotTouchMessagesOutsideTheUsersScope()
        {
            Seed();
            var outsider = world.CreateUser("carol", rules: (AccessRuleType.RECIPIENT_EMAIL, "carol@example.com"));
            await Create(outsider, Rule("all", "Subject", "Contains", "tajne", Act("MarkImportant")));
            Guid id = await world.AddMessage("tajne", new[] { "team@example.com" });
            (await world.MailRulesFor().ApplyToNewMessageAsync(id)).Should().Be(0);
            world.StateOf(outsider.Id, id).Should().BeNull();

            var test = await world.MailRulesFor().TestAsync(outsider.Id, Rule("t", "Subject", "Contains", "tajne", Act("MarkImportant")));
            test.Matched.Should().Be(0, "test działa tylko na wiadomościach z zakresu użytkownika");
            (await world.MailRulesFor().DraftFromMessageAsync(outsider.Id, id)).Should().BeNull();
        }

        [Fact]
        public async Task Validation_RejectsBadInput_AndMarkReadWithoutPermission()
        {
            Seed();
            var service = world.MailRulesFor();
            (await service.CreateAsync(alice.Id, Rule("", "Subject", "Contains", "x", Act("MarkImportant")))).Outcome.Should().Be(MailRuleOutcome.Invalid);
            (await service.CreateAsync(alice.Id, Rule("n", "Subject", "Contains", "x", Act("MoveToFolder", "Nie ma")))).Outcome.Should().Be(MailRuleOutcome.Invalid);
            (await service.CreateAsync(alice.Id, Rule("n", "Subject", "Bad", "x", Act("MarkImportant")))).Outcome.Should().Be(MailRuleOutcome.Invalid);
            (await service.CreateAsync(alice.Id, Rule("n", "Subject", "Contains", "x"))).Outcome.Should().Be(MailRuleOutcome.Invalid);
            (await service.CreateAsync(alice.Id, Rule("n", "Subject", "Contains", "x", Act("SetCategory", category: "a,b")))).Outcome.Should().Be(MailRuleOutcome.Invalid);

            world.UpdateUser(bob.Id, u => u.CanMarkMessagesRead = false);
            var denied = await world.MailRulesFor().CreateAsync(bob.Id, Rule("read", "Subject", "Contains", "x", Act("MarkRead")));
            denied.Outcome.Should().Be(MailRuleOutcome.Invalid);
            denied.Errors.Should().Contain(e => e.Contains("permission"));
        }

        [Fact]
        public async Task Rules_ArePrivate_ToTheirOwner()
        {
            Seed();
            Guid id = await Create(alice, Rule("mine", "Subject", "Contains", "x", Act("MarkImportant")));
            (await world.MailRulesFor().ListAsync(bob.Id)).Should().BeEmpty();
            (await world.MailRulesFor().UpdateAsync(bob.Id, id, Rule("hack", "Subject", "Contains", "x", Act("MarkImportant")))).Outcome.Should().Be(MailRuleOutcome.NotFound);
            (await world.MailRulesFor().DeleteAsync(bob.Id, id)).Outcome.Should().Be(MailRuleOutcome.NotFound);
            (await world.MailRulesFor().RunAsync(bob.Id, id)).Outcome.Should().Be(MailRuleOutcome.NotFound);
            (await world.MailRulesFor().ListAsync(alice.Id)).Should().ContainSingle();
            (await world.MailRulesFor().DeleteAsync(alice.Id, id)).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task Test_ReportsMatches_WithoutChangingAnything_AndRunAppliesToExisting()
        {
            Seed();
            Guid a = await world.AddMessage("alpha raport", new[] { "team@example.com" });
            await world.AddMessage("beta", new[] { "team@example.com" });
            var input = Rule("raport", "Subject", "Contains", "raport", Act("MarkImportant"));

            var test = await world.MailRulesFor().TestAsync(alice.Id, input);
            test.Scanned.Should().Be(2);
            test.Matched.Should().Be(1);
            test.Samples.Single().Id.Should().Be(a);
            world.StateOf(alice.Id, a).Should().BeNull("test na sucho niczego nie zmienia");

            Guid ruleId = await Create(alice, input);
            var run = await world.MailRulesFor().RunAsync(alice.Id, ruleId);
            run.Matched.Should().Be(1);
            world.StateOf(alice.Id, a).IsImportant.Should().BeTrue();
            world.StateOf(bob.Id, a).Should().BeNull();
        }

        [Fact]
        public async Task Draft_FromMessage_ReturnsSenderDomainAndSubject()
        {
            Seed();
            Guid id = await world.AddMessage("Temat testowy", new[] { "team@example.com" });
            var draft = await world.MailRulesFor().DraftFromMessageAsync(alice.Id, id);
            draft.SenderAddress.Should().Be("sender@sender.example");
            draft.SenderDomain.Should().Be("sender.example");
            draft.Subject.Should().Be("Temat testowy");
            draft.Recipients.Should().Contain("team@example.com");
        }

        [Fact]
        public async Task DeletedFolder_MakesActionSkipped_WithWarning()
        {
            Seed();
            await CreateFolder(alice, "Tymczasowy");
            await Create(alice, Rule("t", "Subject", "Contains", "x", Act("MoveToFolder", "Tymczasowy")));
            var folderId = (await world.MailFoldersControllerFor(alice).List()).Single(f => f.Path == "Tymczasowy").Id;
            await world.MailFoldersControllerFor(alice).Delete(folderId);

            (await world.MailRulesFor().ListAsync(alice.Id)).Single().Warnings.Should().ContainSingle();
            Guid id = await world.AddMessage("x", new[] { "team@example.com" });
            (await world.MailRulesFor().ApplyToNewMessageAsync(id)).Should().Be(0);
            (await world.FoldersOf(id, alice)).Should().Equal("Inbox");
        }
    }

    internal static class MailRuleRunResultExtensions
    {
        public static bool Succeeded(this MailRuleRunResult result) => result.Outcome == MailRuleOutcome.Succeeded;
    }
}
