using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-055: grupy obiektów ACL i odwołania $nazwa w regułach.</summary>
    public class AclObjectGroupTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private AclObjectAdministrationService Objects() => new AclObjectAdministrationService(world.NewContext());

        private AccessRuleAdministrationService Rules()
        {
            var c = world.NewContext();
            return new AccessRuleAdministrationService(c, new MessageAccessService(c));
        }

        private Task<AclObjectResult> Create(string name, string kind, params string[] entries) =>
            Objects().CreateAsync(Guid.Empty, new AclObjectCommand { Name = name, Kind = kind, Entries = entries });

        private Task<AccessRulesResult> SetRule(Guid userId, string type, string value) =>
            Rules().ReplaceAsync(Guid.Empty, userId, new AccessRulesInput { Rules = new List<AccessRuleInput> { new() { Type = type, Value = value } } });

        private async Task<string[]> Seen(AppUser user)
        {
            var page = await world.MessagesControllerFor(user).GetSummaries(null, pageSize: 50);
            return page.Results.Select(r => r.Subject).OrderBy(s => s).ToArray();
        }

        [Fact]
        public async Task Create_NormalizesEntries_AndRejectsInvalidAndDuplicates()
        {
            var ok = await Create("Partners", "Email", " Anna@Example.COM ", "bob@example.com");
            ok.Succeeded.Should().BeTrue();
            ok.Group.Entries.Should().Equal("anna@example.com", "bob@example.com");

            var bad = await Create("Bad", "Email", "not-an-address");
            bad.Outcome.Should().Be(AclObjectOutcome.Invalid);

            var dup = await Create("Dup", "Domain", "Example.com", "example.COM");
            dup.Outcome.Should().Be(AclObjectOutcome.Invalid);
            dup.Errors.Should().ContainSingle(e => e.Contains("duplicates"));

            (await Create("Net", "Ip", "10.0.0.5", "10.0.0.0/8", "10.0.0.0/8")).Outcome.Should().Be(AclObjectOutcome.Invalid);
            (await Create("Net2", "Ip", "10.0.0.5", "192.168.0.0/16")).Succeeded.Should().BeTrue();
            (await Create("Mixed", "Ip", "a@b.example")).Outcome.Should().Be(AclObjectOutcome.Invalid);
        }

        [Theory]
        [InlineData("Nope")]
        [InlineData("")]
        [InlineData("1")]
        [InlineData("Ip,Email")]
        public async Task Create_RejectsUnknownKind(string kind)
        {
            (await Create("G", kind)).Outcome.Should().Be(AclObjectOutcome.Invalid);
        }

        [Fact]
        public async Task Create_RejectsDuplicateName_CaseInsensitively()
        {
            (await Create("VIP", "Email")).Succeeded.Should().BeTrue();
            (await Create(" vip ", "Domain")).Outcome.Should().Be(AclObjectOutcome.DuplicateName);
        }

        [Fact]
        public async Task Kind_CannotChange_AndEntriesAreReplaced()
        {
            var g = (await Create("VIP", "Email", "a@x.test", "b@x.test")).Group;
            (await Objects().UpdateAsync(Guid.Empty, g.Id, new AclObjectCommand { Kind = "Domain" })).Outcome.Should().Be(AclObjectOutcome.Invalid);

            var updated = await Objects().UpdateAsync(Guid.Empty, g.Id, new AclObjectCommand { Entries = new[] { "b@x.test", "c@x.test" } });
            updated.Group.Entries.Should().Equal("b@x.test", "c@x.test");
        }

        [Fact]
        public async Task RuleWithReference_ExpandsToEntries_AndFollowsGroupChangesImmediately()
        {
            var alice = world.CreateUser("alice");
            await world.AddMessage("to-bob", new[] { "bob@x.test" });
            await world.AddMessage("to-carol", new[] { "carol@x.test" });
            await world.AddMessage("to-dave", new[] { "dave@x.test" });

            var g = (await Create("Staff", "Email", "bob@x.test", "carol@x.test")).Group;
            (await SetRule(alice.Id, "RECIPIENT_EMAIL", "$staff")).Succeeded.Should().BeTrue();
            (await Seen(alice)).Should().Equal("to-bob", "to-carol");

            await Objects().UpdateAsync(Guid.Empty, g.Id, new AclObjectCommand { Entries = new[] { "dave@x.test" } });
            (await Seen(alice)).Should().Equal("to-dave");

            await Objects().UpdateAsync(Guid.Empty, g.Id, new AclObjectCommand { Entries = new string[0] });
            (await Seen(alice)).Should().BeEmpty("an empty group matches nothing (deny by default)");
        }

        [Fact]
        public async Task IpGroup_MatchesAddressesAndSubnets()
        {
            var alice = world.CreateUser("alice");
            await world.AddMessage(new TestMessageSpec { Subject = "in-subnet", Recipients = new[] { "x@x.test" }, ClientIp = "10.20.30.40" });
            await world.AddMessage(new TestMessageSpec { Subject = "exact", Recipients = new[] { "x@x.test" }, ClientIp = "192.168.1.5" });
            await world.AddMessage(new TestMessageSpec { Subject = "outside", Recipients = new[] { "x@x.test" }, ClientIp = "172.16.0.1" });

            await Create("Office", "Ip", "10.0.0.0/8", "192.168.1.5");
            (await SetRule(alice.Id, "SOURCE_IP", "$Office")).Succeeded.Should().BeTrue();
            (await Seen(alice)).Should().Equal("exact", "in-subnet");
        }

        [Fact]
        public async Task SavingReference_ValidatesExistenceKindAndRuleType()
        {
            var alice = world.CreateUser("alice");
            await Create("Domains", "Domain", "x.test");

            var missing = await SetRule(alice.Id, "RECIPIENT_EMAIL", "$nothing");
            missing.Outcome.Should().Be(AccessRulesOutcome.Invalid);

            var wrongKind = await SetRule(alice.Id, "RECIPIENT_EMAIL", "$domains");
            wrongKind.Outcome.Should().Be(AccessRulesOutcome.Invalid);

            (await SetRule(alice.Id, "SMTP_LISTENER", "$domains")).Outcome.Should().Be(AccessRulesOutcome.Invalid);
            (await SetRule(alice.Id, "SENDER_DOMAIN", "$domains")).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task UsedGroup_CannotBeDeletedOrRenamed_UntilUnreferenced()
        {
            var alice = world.CreateUser("alice");
            var g = (await Create("Staff", "Email", "bob@x.test")).Group;
            await SetRule(alice.Id, "RECIPIENT_EMAIL", "$staff");

            (await Objects().DeleteAsync(Guid.Empty, g.Id)).Outcome.Should().Be(AclObjectOutcome.InUse);
            (await Objects().UpdateAsync(Guid.Empty, g.Id, new AclObjectCommand { Name = "Other" })).Outcome.Should().Be(AclObjectOutcome.InUse);
            (await Objects().GetAsync(g.Id)).UsedByRules.Should().Be(1);

            await SetRule(alice.Id, "RECIPIENT_EMAIL", "bob@x.test");
            (await Objects().DeleteAsync(Guid.Empty, g.Id)).Succeeded.Should().BeTrue();
            (await Objects().DeleteAsync(Guid.Empty, g.Id)).Outcome.Should().Be(AclObjectOutcome.NotFound);
        }

        [Fact]
        public async Task Expression_WithReference_ParsesAndKeepsReference()
        {
            var parsed = AccessExpression.Parse("RECIPIENT_EMAIL = $Staff AND SOURCE_IP = $\"Office net\"");
            parsed.Succeeded.Should().BeFalse("a $ reference with spaces must be quoted as a whole");

            var ok = AccessExpression.Parse("RECIPIENT_EMAIL = \"$Staff team\" AND SOURCE_IP = $Office");
            ok.Succeeded.Should().BeTrue();
            ok.Root.Rules.Select(r => r.Value).Should().BeEquivalentTo(new[] { "$Staff team", "$Office" });
            AccessExpression.Parse(AccessExpression.Format(ok.Root)).Succeeded.Should().BeTrue();
        }

        [Fact]
        public void Reference_InUnexpandedPrincipal_MatchesNothing()
        {
            var predicate = new MessageAccessService(world.NewContext()).GetScopePredicate(
                AccessPrincipal.User(Guid.NewGuid(), new AccessRuleSnapshot(AccessRuleType.SOURCE_IP, "$net")));
            AccessExpressionTester.Matches(predicate, AccessExpressionTester.BuildMessage(new AccessSampleMessage { ClientAddress = "10.0.0.1" })).Should().BeFalse();
        }
    }
}
