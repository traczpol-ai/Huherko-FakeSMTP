using System;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.MailRules;
using Xunit;

namespace Huherko.FakeSmtp.Tests.MailRules
{
    /// <summary>Security re-audit RA-001..RA-003: envelope-only (BCC) recipients must not reach mail-rule facts of a user who may not see them.</summary>
    public class MailRuleHiddenRecipientTests
    {
        private const string Envelope = "alice@test.local, hidden@elsewhere.example";
        private const string HeaderRecipients = ",alice@test.local,";

        [Fact]
        public void User_WithoutPermission_DoesNotSeeEnvelopeOnlyRecipient()
        {
            AccessPrincipal user = AccessPrincipal.User(Guid.NewGuid());

            MailRuleFacts facts = MailRuleFacts.From("s@test.local", Envelope, HeaderRecipients, "subject", "body", user);

            facts.Recipients.Should().Contain("alice@test.local");
            facts.Recipients.Should().NotContain("hidden@elsewhere.example");
        }

        [Fact]
        public void Administrator_SeesAllEnvelopeRecipients()
        {
            MailRuleFacts facts = MailRuleFacts.From("s@test.local", Envelope, HeaderRecipients, "subject", "body", AccessPrincipal.Administrator(Guid.NewGuid()));

            facts.Recipients.Should().Contain("hidden@elsewhere.example");
        }

        [Fact]
        public void User_WithViewAllRecipientsPermission_SeesAllEnvelopeRecipients()
        {
            AccessPrincipal user = AccessPrincipal.User(Guid.NewGuid()).WithAllRecipientsVisible();

            MailRuleFacts.From("s@test.local", Envelope, HeaderRecipients, "subject", "body", user)
                .Recipients.Should().Contain("hidden@elsewhere.example");
        }

        [Fact]
        public void RecipientCondition_DoesNotMatchHiddenAddress_ForUserWithoutPermission()
        {
            AccessPrincipal user = AccessPrincipal.User(Guid.NewGuid());
            MailRuleFacts facts = MailRuleFacts.From("s@test.local", Envelope, HeaderRecipients, "subject", "body", user);
            var condition = new MailRuleCondition { Field = "recipient", Operator = "startsWith", Value = "hidden@" };

            MailRuleMatcher.Matches(condition, facts).Should().BeFalse();
        }
    }
}
