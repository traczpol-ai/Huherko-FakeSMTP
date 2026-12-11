using System.Linq;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-054: parser tekstowych wyrażeń reguł dostępu.</summary>
    public class AccessExpressionTests
    {
        [Fact]
        public void SingleRule_IsNormalizedAndWrappedInOrGroup()
        {
            var r = AccessExpression.Parse("recipient_email = \"Anna@Example.COM\"");
            r.Succeeded.Should().BeTrue();
            r.Root.Operator.Should().Be(AccessRuleGroupOperator.Or);
            r.Root.Rules.Should().ContainSingle().Which.Should().Be(new AccessRuleSnapshot(AccessRuleType.RECIPIENT_EMAIL, "anna@example.com"));
        }

        [Fact]
        public void AndBindsStrongerThanOr()
        {
            var r = AccessExpression.Parse("SOURCE_IP = 10.0.0.1 OR SENDER_DOMAIN = a.pl AND SMTP_LISTENER = 2525");
            r.Succeeded.Should().BeTrue();
            r.Root.Operator.Should().Be(AccessRuleGroupOperator.Or);
            r.Root.Rules.Select(x => x.Type).Should().Equal(AccessRuleType.SOURCE_IP);
            var child = r.Root.ChildGroups.Should().ContainSingle().Subject;
            child.Operator.Should().Be(AccessRuleGroupOperator.And);
            child.Rules.Select(x => x.Type).Should().Equal(AccessRuleType.SENDER_DOMAIN, AccessRuleType.SMTP_LISTENER);
        }

        [Fact]
        public void ParenthesesChangeGrouping()
        {
            var r = AccessExpression.Parse("(SOURCE_IP = 10.0.0.1 OR SOURCE_IP = 10.0.0.2) AND SENDER_DOMAIN = a.pl");
            r.Succeeded.Should().BeTrue();
            r.Root.Operator.Should().Be(AccessRuleGroupOperator.And);
            r.Root.Rules.Should().ContainSingle().Which.Type.Should().Be(AccessRuleType.SENDER_DOMAIN);
            r.Root.ChildGroups.Should().ContainSingle().Which.Operator.Should().Be(AccessRuleGroupOperator.Or);
        }

        [Fact]
        public void SameOperatorIsFlattened()
        {
            var r = AccessExpression.Parse("SOURCE_IP = 10.0.0.1 OR (SOURCE_IP = 10.0.0.2 OR SOURCE_IP = 10.0.0.3)");
            r.Root.Rules.Should().HaveCount(3);
            r.Root.ChildGroups.Should().BeEmpty();
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("SOURCE_IP")]
        [InlineData("SOURCE_IP =")]
        [InlineData("SOURCE_IP = 10.0.0.1 AND")]
        [InlineData("(SOURCE_IP = 10.0.0.1")]
        [InlineData("SOURCE_IP = 10.0.0.1)")]
        [InlineData("NOT SOURCE_IP = 10.0.0.1")]
        [InlineData("SOURCE_IP = 999.1.1.1")]
        [InlineData("UNKNOWN = x")]
        [InlineData("1 = x")]
        [InlineData("SOURCE_IP,RECIPIENT_EMAIL = x")]
        [InlineData("RECIPIENT_EMAIL = \"unterminated")]
        [InlineData("AND SOURCE_IP = 10.0.0.1")]
        [InlineData("SOURCE_IP = 10.0.0.1 SOURCE_IP = 10.0.0.2")]
        public void InvalidInput_IsRejectedWithPosition(string text)
        {
            var r = AccessExpression.Parse(text);
            r.Succeeded.Should().BeFalse();
            r.Errors.Should().ContainSingle().Which.Position.Should().BeGreaterThan(0);
        }

        [Fact]
        public void Limits_AreEnforced()
        {
            AccessExpression.Parse(new string('(', AccessExpression.MaxDepth + 2) + "SOURCE_IP = 10.0.0.1" + new string(')', AccessExpression.MaxDepth + 2))
                .Succeeded.Should().BeFalse();
            AccessExpression.Parse(new string('x', AccessExpression.MaxLength + 1)).Succeeded.Should().BeFalse();
            string many = string.Join(" OR ", Enumerable.Range(1, AccessExpression.MaxRules + 1).Select(i => $"SOURCE_IP = 10.0.{i / 250}.{i % 250}"));
            AccessExpression.Parse(many).Succeeded.Should().BeFalse();
        }

        [Fact]
        public void InjectionLikeValues_AreOnlyData()
        {
            var r = AccessExpression.Parse("RECIPIENT_EMAIL = \"a@x.pl\" OR 1=1; DROP TABLE Messages; --");
            r.Succeeded.Should().BeFalse();
        }

        [Fact]
        public void FormatThenParse_RoundTrips()
        {
            var parsed = AccessExpression.Parse("(SOURCE_IP = 10.0.0.1 OR SOURCE_IP_SUBNET = 192.168.0.0/16) AND (SENDER_DOMAIN = a.pl OR SENDER_DOMAIN = b.pl)");
            parsed.Succeeded.Should().BeTrue();
            string text = AccessExpression.Format(parsed.Root);
            var again = AccessExpression.Parse(text);
            again.Succeeded.Should().BeTrue();
            AccessExpression.Format(again.Root).Should().Be(text);
        }

        [Fact]
        public void QuotedValueEscapes_RoundTrip()
        {
            var parsed = AccessExpression.Parse("HEADER_FROM = \"a@x.pl\"");
            AccessExpression.Format(parsed.Root).Should().Be("HEADER_FROM = \"a@x.pl\"");
        }
    }
}
