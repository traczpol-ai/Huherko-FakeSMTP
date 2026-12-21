using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>ADR-057: wyrażenia AND/OR/nawiasy i grupy obiektów w politykach relay.</summary>
    public class RelayExpressionTests : IDisposable
    {
        private readonly SqliteInMemory sqlite = new();
        private readonly FakeSmtpDbContext db;
        private readonly RelayRuleAdministrationService service;

        public RelayExpressionTests()
        {
            db = new FakeSmtpDbContext(sqlite.ContextOptions);
            service = new RelayRuleAdministrationService(db,
                new TestOptionsMonitor<RelayOptions>(new RelayOptions { Enabled = true, SmtpServer = "relay.test" }), Substitute.For<IAuditLog>());
        }

        public void Dispose()
        {
            db.Dispose();
            sqlite.Dispose();
        }

        private static RelayRuleInput Rule(string name, string action, string expression) =>
            new() { Name = name, Action = action, Scope = "BOTH", Expression = expression, TargetHost = action == "BLOCK" ? null : "relay.test" };

        private void AddGroup(string name, AclObjectKind kind, params string[] values)
        {
            db.AclObjectGroups.Add(new AclObjectGroup
            {
                Name = name,
                NormalizedName = AclObjectGroup.NormalizeName(name),
                Kind = kind,
                Entries = values.Select(v => new AclObjectEntry { Value = v }).ToList(),
            });
            db.SaveChanges();
        }

        private async Task<string> DecideAsync(string sender, string recipient, string clientIp = null)
        {
            var result = await service.TestAsync(new RelayRuleTestInput
            {
                Sender = sender,
                Recipients = new List<string> { recipient },
                ClientIp = clientIp,
                Mode = "MANUAL",
            });
            result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors.SelectMany(e => e.Value)));
            return result.Test.Decisions.Single().Action;
        }

        [Fact]
        public void Parse_AcceptsInSyntaxAndNestedGroups()
        {
            var (root, errors) = RelayExpression.Parse("SENDER_DOMAIN = A.com AND (SOURCE_IP = 10.0.0.1 OR RECIPIENT_DOMAIN IN Partners)");
            errors.Should().BeEmpty();
            ExpressionCore.Format(root).Should().Be("SENDER_DOMAIN = \"a.com\" AND (SOURCE_IP = \"10.0.0.1\" OR RECIPIENT_DOMAIN = \"$Partners\")");
        }

        [Fact]
        public async Task Replace_AcceptsQuotedAddressLiteral()
        {
            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput> { Rule("Security", "FORWARD", "SENDER_EMAIL=\"security@tes.test\"") },
            });
            result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors?.SelectMany(e => e.Value) ?? Array.Empty<string>()));
            result.Rules.Rules.Single().Expression.Should().Be("SENDER_EMAIL = \"security@tes.test\"");
        }

        [Fact]
        public async Task Replace_ReportsReasonAndPositionForBrokenExpression()
        {
            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput> { Rule("Broken", "FORWARD", "SENDER_EMAIL = \"security@tes.test") },
            });
            result.Succeeded.Should().BeFalse();
            result.Errors["rules[0].expression"].Single().Should().Contain("Unterminated quoted value").And.Contain("at character");
        }

        [Theory]
        [InlineData("SENDER_EMAIL=\"security@tes.test\"")]
        [InlineData("SENDER_EMAIL = \"security@tes.test\"")]
        [InlineData("SENDER_EMAIL=security@tes.test")]
        [InlineData("sender_email = \"Security@TES.test\"")]
        public void Parse_AcceptsQuotedAndBareLiterals(string text)
        {
            var (root, errors) = RelayExpression.Parse(text);
            errors.Should().BeEmpty();
            ExpressionCore.Format(root).Should().Be("SENDER_EMAIL = \"security@tes.test\"");
        }

        [Theory]
        [InlineData("SOURCE_HOST = $hosts")]
        [InlineData("UNKNOWN = a.com")]
        [InlineData("SENDER_DOMAIN = a.com AND")]
        [InlineData("NOT SENDER_DOMAIN = a.com")]
        public void Parse_RejectsInvalid(string text)
        {
            RelayExpression.Parse(text).Errors.Should().NotBeEmpty();
        }

        [Fact]
        public void FromConditions_MatchesLegacySemantics()
        {
            var conditions = new[]
            {
                new RelayRuleCondition { Type = RelayRuleConditionType.SENDER_DOMAIN, Value = "a.com" },
                new RelayRuleCondition { Type = RelayRuleConditionType.SENDER_DOMAIN, Value = "b.com" },
                new RelayRuleCondition { Type = RelayRuleConditionType.RECIPIENT_DOMAIN, Value = "c.com" },
            };
            ExpressionCore.Format(RelayExpression.FromConditions(conditions))
                .Should().Be("(SENDER_DOMAIN = \"a.com\" OR SENDER_DOMAIN = \"b.com\") AND RECIPIENT_DOMAIN = \"c.com\"");
        }

        [Fact]
        public async Task Expression_AndOrParentheses_DecideAsWritten()
        {
            await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput>
                {
                    Rule("partners", "FORWARD", "SENDER_DOMAIN = corp.test AND (RECIPIENT_DOMAIN = a.test OR RECIPIENT_DOMAIN = b.test)"),
                },
            });

            (await DecideAsync("x@corp.test", "u@a.test")).Should().Be("FORWARD");
            (await DecideAsync("x@corp.test", "u@b.test")).Should().Be("FORWARD");
            (await DecideAsync("x@corp.test", "u@c.test")).Should().Be("NO_MATCH");
            (await DecideAsync("x@other.test", "u@a.test")).Should().Be("NO_MATCH");
        }

        [Fact]
        public async Task GroupReference_ExpandsAndFollowsGroupChanges()
        {
            AddGroup("Partners", AclObjectKind.Domain, "a.test", "b.test");
            var saved = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput> { Rule("to partners", "FORWARD", "RECIPIENT_DOMAIN IN partners") },
            });
            saved.Succeeded.Should().BeTrue();
            saved.Rules.Rules.Single().Expression.Should().Be("RECIPIENT_DOMAIN = \"$partners\"");

            (await DecideAsync("x@corp.test", "u@b.test")).Should().Be("FORWARD");
            (await DecideAsync("x@corp.test", "u@c.test")).Should().Be("NO_MATCH");

            var group = db.AclObjectGroups.Single();
            db.AclObjectEntries.Add(new AclObjectEntry { GroupId = group.Id, Value = "c.test" });
            db.SaveChanges();
            (await DecideAsync("x@corp.test", "u@c.test")).Should().Be("FORWARD");
        }

        [Fact]
        public async Task GroupReference_ProvidedToEngineThroughProvider()
        {
            AddGroup("Partners", AclObjectKind.Domain, "a.test");
            await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput> { Rule("to partners", "BLOCK", "RECIPIENT_DOMAIN IN partners") },
            });
            var rules = db.RelayRules.ToList();
            var snapshot = RelayRuleSnapshot.From(rules.Single(), EfRelayRuleProvider.LoadGroups(db, rules));
            RelayRuleEngine.Matches(snapshot, RelayMessageFacts.ForComposedMessage("x@corp.test"), RelayRuleEngine.NormalizeRecipient("u@a.test")).Should().BeTrue();
            RelayRuleEngine.Matches(snapshot, RelayMessageFacts.ForComposedMessage("x@corp.test"), RelayRuleEngine.NormalizeRecipient("u@z.test")).Should().BeFalse();
        }

        [Fact]
        public async Task MissingOrWrongKindGroup_IsRejected()
        {
            AddGroup("Nets", AclObjectKind.Ip, "10.0.0.0/8");
            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput>
                {
                    Rule("missing", "FORWARD", "RECIPIENT_DOMAIN IN nope"),
                    Rule("wrong", "FORWARD", "RECIPIENT_DOMAIN IN nets"),
                },
            });
            result.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            result.Errors.Keys.Should().Contain("rules[0].expression").And.Contain("rules[1].expression");
            db.RelayRules.Should().BeEmpty();
        }

        [Fact]
        public async Task ExpressionAndConditions_TogetherAreRejected()
        {
            var input = Rule("both", "FORWARD", "SENDER_DOMAIN = a.test");
            input.Conditions = new List<RelayRuleConditionInput> { new() { Type = "SENDER_DOMAIN", Value = "b.test" } };
            var result = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput { Rules = new List<RelayRuleInput> { input } });
            result.Outcome.Should().Be(RelayRulesOutcome.Invalid);
            result.Errors.Keys.Should().Contain("rules[0].expression");
        }

        [Fact]
        public async Task LegacyRule_IsShownAsExpression_AndShadowedRuleWarns()
        {
            var legacy = new RelayRuleInput
            {
                Name = "legacy", Action = "FORWARD", Scope = "BOTH", TargetHost = "relay.test",
                Conditions = new List<RelayRuleConditionInput> { new() { Type = "SENDER_DOMAIN", Value = "a.test" } },
            };
            var saved = await service.ReplaceAsync(Guid.Empty, new RelayRulesInput
            {
                Rules = new List<RelayRuleInput> { legacy, Rule("shadowed", "BLOCK", "SENDER_DOMAIN = a.test") },
            });
            saved.Succeeded.Should().BeTrue();
            saved.Rules.Rules[0].Expression.Should().Be("SENDER_DOMAIN = \"a.test\"");
            saved.Rules.Rules[0].Warnings.Should().BeEmpty();
            saved.Rules.Rules[1].Warnings.Should().ContainSingle().Which.Should().Contain("conflicts with").And.Contain("legacy");
        }
    }
}
