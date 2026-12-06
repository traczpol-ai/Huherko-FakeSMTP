using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Relay;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Relay
{
    /// <summary>
    /// ADR-048: normalizacja wartości warunków, dane wiadomości (w tym nagłówki Received) i ocena reguł relay:
    /// pierwsza pasująca reguła decyduje, AND między typami, OR w typie, brak dopasowania = blokada.
    /// </summary>
    public class RelayRuleEngineTests
    {
        [Theory]
        [InlineData(RelayRuleConditionType.SENDER_EMAIL, " <Jan.Kowalski@Example.COM> ", "jan.kowalski@example.com")]
        [InlineData(RelayRuleConditionType.RECIPIENT_EMAIL, "a@xn--zca.example", "a@ß.example")]
        [InlineData(RelayRuleConditionType.SENDER_DOMAIN, "@Example.com", "example.com")]
        [InlineData(RelayRuleConditionType.RECIPIENT_DOMAIN, "*.Example.com.", "*.example.com")]
        [InlineData(RelayRuleConditionType.SOURCE_HOST, "MX1.Example.com", "mx1.example.com")]
        [InlineData(RelayRuleConditionType.RELAY_HOST, "*.google.com", "*.google.com")]
        [InlineData(RelayRuleConditionType.SOURCE_IP, "::ffff:192.0.2.10", "192.0.2.10")]
        [InlineData(RelayRuleConditionType.SOURCE_IP, "10.0.0.0/8", "10.0.0.0/8")]
        [InlineData(RelayRuleConditionType.RELAY_IP, "2001:DB8::/32", "2001:db8::/32")]
        public void Normalize_AcceptsAndCanonicalizes(RelayRuleConditionType type, string raw, string expected)
        {
            RelayRuleValueNormalizer.TryNormalize(type, raw, out string normalized, out string error).Should().BeTrue(error);
            normalized.Should().Be(expected);
        }

        [Theory]
        [InlineData(RelayRuleConditionType.SENDER_EMAIL, "not-an-address")]
        [InlineData(RelayRuleConditionType.RECIPIENT_EMAIL, "postmaster")]
        [InlineData(RelayRuleConditionType.SENDER_DOMAIN, "a@b.com")]
        [InlineData(RelayRuleConditionType.SENDER_DOMAIN, "*")]
        [InlineData(RelayRuleConditionType.RECIPIENT_DOMAIN, "foo.*.com")]
        [InlineData(RelayRuleConditionType.SOURCE_HOST, "192.0.2.1")]
        [InlineData(RelayRuleConditionType.SOURCE_HOST, "[192.0.2.1]")]
        [InlineData(RelayRuleConditionType.SOURCE_IP, "300.1.1.1")]
        [InlineData(RelayRuleConditionType.SOURCE_IP, "10.0.0.5/8")]
        [InlineData(RelayRuleConditionType.RELAY_IP, "mail.example.com")]
        [InlineData(RelayRuleConditionType.SOURCE_IP, "  ")]
        public void Normalize_RejectsInvalidValues(RelayRuleConditionType type, string raw)
        {
            RelayRuleValueNormalizer.TryNormalize(type, raw, out _, out string error).Should().BeFalse();
            error.Should().NotBeNullOrWhiteSpace();
        }

        [Theory]
        [InlineData("192.0.2.25", "192.0.2.25")]
        [InlineData("[2001:DB8::25]", "2001:db8::25")]
        [InlineData("SMTP.Example.COM.", "smtp.example.com")]
        [InlineData("poczta.zażółć.pl", "poczta.xn--za-6ja4f8n1l.pl")]
        [InlineData("relay-1", "relay-1")]
        public void TargetHost_AcceptsIpOrDnsName(string raw, string expected)
        {
            RelayRuleValueNormalizer.TryNormalizeTargetHost(raw, out string normalized, out string error).Should().BeTrue(error);
            normalized.Should().Be(expected);
        }

        [Theory]
        [InlineData("")]
        [InlineData("smtp.example.com:25")]
        [InlineData("user@example.com")]
        [InlineData("-bad.example.com")]
        [InlineData("a..b")]
        [InlineData("1234")]
        [InlineData("http://smtp.example.com")]
        public void TargetHost_RejectsInvalid(string raw)
        {
            RelayRuleValueNormalizer.TryNormalizeTargetHost(raw, out _, out _).Should().BeFalse();
        }

        [Theory]
        [InlineData("example.com", "example.com", true)]
        [InlineData("example.com", "mail.example.com", false)]
        [InlineData("*.example.com", "mail.example.com", true)]
        [InlineData("*.example.com", "a.b.example.com", true)]
        [InlineData("*.example.com", "example.com", false)]
        [InlineData("*.example.com", "badexample.com", false)]
        public void DomainMatches_ExactOrSubdomainWildcard(string pattern, string domain, bool expected)
        {
            RelayRuleValueNormalizer.DomainMatches(pattern, domain).Should().Be(expected);
        }

        [Theory]
        [InlineData("10.0.0.0/8", "10.200.3.4", true)]
        [InlineData("10.0.0.0/8", "11.0.0.1", false)]
        [InlineData("192.0.2.10", "192.0.2.10", true)]
        [InlineData("192.0.2.10", "::ffff:192.0.2.10", true)]
        [InlineData("2001:db8::/32", "2001:db8:1::5", true)]
        [InlineData("2001:db8::/32", "2001:db9::5", false)]
        public void IpMatches_AddressOrSubnet(string pattern, string ip, bool expected)
        {
            RelayRuleValueNormalizer.IpMatches(pattern, AclAddressNormalizer.IpToBytes(IPAddress.Parse(ip))).Should().Be(expected);
        }

        private static Message SmtpMessage(string received = null, string clientIp = "203.0.113.9", string helo = "edge.sender.test",
            MessageAclDataGaps gaps = MessageAclDataGaps.None)
        {
            string headers = (received != null ? received.TrimEnd() + "\r\n" : string.Empty)
                + "From: Header Person <header@brand.test>\r\nTo: x@customer.test\r\nSubject: s\r\n\r\nbody\r\n";
            var ip = IPAddress.Parse(clientIp);
            return new Message
            {
                Id = Guid.NewGuid(),
                From = "bounce@mailer.test",
                To = "x@customer.test",
                Data = Encoding.ASCII.GetBytes(headers),
                AclDataSource = MessageAclDataSource.Smtp,
                AclDataGaps = gaps,
                EnvelopeFrom = "bounce@mailer.test",
                EnvelopeFromDomain = "mailer.test",
                HeaderFrom = "header@brand.test",
                HeaderFromDomain = "brand.test",
                ClientAddress = AclAddressNormalizer.NormalizeIp(ip),
                ClientAddressBytes = AclAddressNormalizer.IpToBytes(ip),
                ClientName = helo,
            };
        }

        [Fact]
        public void Facts_FromSmtpMessage_ContainEnvelopeAndHeaderSender_ClientAndReceivedServers()
        {
            const string received =
                "Received: from mail-ed1-f54.google.com (mail-ed1-f54.google.com [209.85.208.54])\r\n" +
                "\tby mx.partner.test (Postfix) with ESMTPS id 4Xyz; Sun, 6 Dec 2026 10:00:00 +0000\r\n" +
                "Received: from [10.1.2.3] (unknown [IPv6:2001:db8::7]) by smtp.internal.test with ESMTPSA; Sun, 6 Dec 2026 09:59:00 +0000\r\n" +
                "Received: from MX.Example.COM. (HELO mx) (198.51.100.20) by relay.example.net; Sun, 6 Dec 2026 09:58:00 +0000";

            RelayMessageFacts facts = RelayMessageFacts.FromMessage(SmtpMessage(received));

            facts.SenderAddresses.Should().BeEquivalentTo(new[] { "bounce@mailer.test", "header@brand.test" });
            facts.SenderDomains.Should().BeEquivalentTo(new[] { "mailer.test", "brand.test" });
            facts.ClientName.Should().Be("edge.sender.test");
            new IPAddress(facts.ClientIp).ToString().Should().Be("::ffff:203.0.113.9");
            facts.ReceivedHosts.Should().BeEquivalentTo(new[]
            {
                "mail-ed1-f54.google.com", "mx.partner.test", "smtp.internal.test", "mx.example.com", "relay.example.net",
            });
            facts.ReceivedIps.Select(b => AclAddressNormalizer.NormalizeIp(new IPAddress(b))).Should()
                .BeEquivalentTo(new[] { "209.85.208.54", "10.1.2.3", "2001:db8::7", "198.51.100.20" });
        }

        [Fact]
        public void Facts_IgnoreValuesMarkedAsGaps_AndBrokenReceivedHeaders()
        {
            var message = SmtpMessage("Received: (((((( garbage without clauses", gaps: MessageAclDataGaps.ClientAddress | MessageAclDataGaps.ClientName | MessageAclDataGaps.HeaderFrom);

            RelayMessageFacts facts = RelayMessageFacts.FromMessage(message);

            facts.ClientIp.Should().BeNull("adres klienta oznaczony jako niepewny (np. import .eml) nie może pasować do reguły");
            facts.ClientName.Should().BeNull();
            facts.SenderAddresses.Should().BeEquivalentTo(new[] { "bounce@mailer.test" });
            facts.ReceivedHosts.Should().BeEmpty();
        }

        [Fact]
        public void Facts_HeloAddressLiteral_IsNotAHostName()
        {
            RelayMessageFacts.FromMessage(SmtpMessage(helo: "[192.0.2.1]")).ClientName.Should().BeNull();
        }

        private static RelayRuleSnapshot Rule(string name, RelayRuleAction action, params (RelayRuleConditionType Type, string Value)[] conditions) =>
            Rule(name, action, RelayRuleScope.AUTOMATIC, conditions);

        private static RelayRuleSnapshot Rule(string name, RelayRuleAction action, RelayRuleScope scope, params (RelayRuleConditionType Type, string Value)[] conditions) =>
            new RelayRuleSnapshot
            {
                Name = name,
                Action = action,
                Scope = scope,
                RedirectTo = action == RelayRuleAction.REDIRECT ? new[] { "qa@team.test" } : Array.Empty<string>(),
                Conditions = conditions.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(c => c.Value).ToList()),
            };

        [Fact]
        public void Decide_WithoutRules_IsNoMatch()
        {
            var decision = RelayRuleEngine.Decide(Array.Empty<RelayRuleSnapshot>(), RelayMessageFacts.FromMessage(SmtpMessage()), "x@customer.test", RelayMode.Automatic);
            decision.IsNoMatch.Should().BeTrue();
            decision.IsAllowed.Should().BeFalse();
        }

        [Fact]
        public void Decide_RuleWithoutConditions_MatchesNothing()
        {
            var rule = new RelayRuleSnapshot { Name = "empty", Action = RelayRuleAction.FORWARD, Scope = RelayRuleScope.BOTH };
            RelayRuleEngine.Decide(new[] { rule }, RelayMessageFacts.FromMessage(SmtpMessage()), "x@customer.test", RelayMode.Automatic)
                .IsNoMatch.Should().BeTrue();
        }

        public static TheoryData<RelayRuleConditionType, string, bool> SingleConditionCases => new()
        {
            { RelayRuleConditionType.SENDER_EMAIL, "bounce@mailer.test", true },
            { RelayRuleConditionType.SENDER_EMAIL, "header@brand.test", true },
            { RelayRuleConditionType.SENDER_EMAIL, "other@mailer.test", false },
            { RelayRuleConditionType.SENDER_DOMAIN, "brand.test", true },
            { RelayRuleConditionType.SENDER_DOMAIN, "*.mailer.test", false },
            { RelayRuleConditionType.RECIPIENT_EMAIL, "x@customer.test", true },
            { RelayRuleConditionType.RECIPIENT_EMAIL, "y@customer.test", false },
            { RelayRuleConditionType.RECIPIENT_DOMAIN, "customer.test", true },
            { RelayRuleConditionType.RECIPIENT_DOMAIN, "other.test", false },
            { RelayRuleConditionType.SOURCE_IP, "203.0.113.0/24", true },
            { RelayRuleConditionType.SOURCE_IP, "203.0.113.10", false },
            { RelayRuleConditionType.SOURCE_HOST, "*.sender.test", true },
            { RelayRuleConditionType.SOURCE_HOST, "mx.partner.test", false },
            { RelayRuleConditionType.RELAY_HOST, "mx.partner.test", true },
            { RelayRuleConditionType.RELAY_HOST, "*.google.com", true },
            { RelayRuleConditionType.RELAY_HOST, "edge.sender.test", false },
            { RelayRuleConditionType.RELAY_IP, "209.85.0.0/16", true },
            { RelayRuleConditionType.RELAY_IP, "203.0.113.9", false },
        };

        [Theory]
        [MemberData(nameof(SingleConditionCases))]
        public void Decide_EachConditionType(RelayRuleConditionType type, string value, bool matches)
        {
            const string received = "Received: from mail-ed1-f54.google.com (mail-ed1-f54.google.com [209.85.208.54]) by mx.partner.test; Sun, 6 Dec 2026 10:00:00 +0000";
            var facts = RelayMessageFacts.FromMessage(SmtpMessage(received));

            var decision = RelayRuleEngine.Decide(new[] { Rule("r", RelayRuleAction.FORWARD, (type, value)) }, facts, "X@Customer.test", RelayMode.Automatic);

            decision.IsAllowed.Should().Be(matches);
            if (matches)
            {
                decision.Targets.Should().Equal("x@customer.test");
            }
        }

        [Fact]
        public void Decide_AndBetweenTypes_OrWithinType()
        {
            var facts = RelayMessageFacts.FromMessage(SmtpMessage());
            var rule = Rule("r", RelayRuleAction.FORWARD,
                (RelayRuleConditionType.SENDER_DOMAIN, "nope.test"),
                (RelayRuleConditionType.SENDER_DOMAIN, "mailer.test"),
                (RelayRuleConditionType.RECIPIENT_DOMAIN, "customer.test"));

            RelayRuleEngine.Decide(new[] { rule }, facts, "x@customer.test", RelayMode.Automatic).IsAllowed.Should().BeTrue();
            RelayRuleEngine.Decide(new[] { rule }, facts, "x@elsewhere.test", RelayMode.Automatic).IsAllowed.Should().BeFalse("drugi typ warunku nie pasuje");
        }

        [Fact]
        public void Decide_FirstMatchingRuleWins_BlockBeforeForward()
        {
            var facts = RelayMessageFacts.FromMessage(SmtpMessage());
            var rules = new[]
            {
                Rule("block ceo", RelayRuleAction.BLOCK, (RelayRuleConditionType.RECIPIENT_EMAIL, "ceo@customer.test")),
                Rule("all customer", RelayRuleAction.FORWARD, (RelayRuleConditionType.RECIPIENT_DOMAIN, "customer.test")),
                Rule("redirect", RelayRuleAction.REDIRECT, (RelayRuleConditionType.RECIPIENT_DOMAIN, "customer.test")),
            };

            var ceo = RelayRuleEngine.Decide(rules, facts, "ceo@customer.test", RelayMode.Automatic);
            ceo.Rule.Name.Should().Be("block ceo");
            ceo.IsAllowed.Should().BeFalse();

            var other = RelayRuleEngine.Decide(rules, facts, "x@customer.test", RelayMode.Automatic);
            other.Rule.Name.Should().Be("all customer");
            other.Targets.Should().Equal("x@customer.test");
        }

        [Fact]
        public void Decide_Redirect_ReturnsTargetsInsteadOfRecipient()
        {
            var decision = RelayRuleEngine.Decide(new[] { Rule("r", RelayRuleAction.REDIRECT, (RelayRuleConditionType.SENDER_DOMAIN, "mailer.test")) },
                RelayMessageFacts.FromMessage(SmtpMessage()), "x@customer.test", RelayMode.Automatic);
            decision.Targets.Should().Equal("qa@team.test");
        }

        [Theory]
        [InlineData(RelayRuleScope.AUTOMATIC, RelayMode.Automatic, true)]
        [InlineData(RelayRuleScope.AUTOMATIC, RelayMode.Manual, false)]
        [InlineData(RelayRuleScope.MANUAL, RelayMode.Automatic, false)]
        [InlineData(RelayRuleScope.MANUAL, RelayMode.Manual, true)]
        [InlineData(RelayRuleScope.BOTH, RelayMode.Automatic, true)]
        [InlineData(RelayRuleScope.BOTH, RelayMode.Manual, true)]
        public void Decide_RespectsScope(RelayRuleScope scope, RelayMode mode, bool allowed)
        {
            var rule = Rule("r", RelayRuleAction.FORWARD, scope, (RelayRuleConditionType.RECIPIENT_DOMAIN, "customer.test"));
            RelayRuleEngine.Decide(new[] { rule }, RelayMessageFacts.FromMessage(SmtpMessage()), "x@customer.test", mode).IsAllowed.Should().Be(allowed);
        }

        [Fact]
        public void Decide_ComposedMessage_HasNoServerData_SoServerConditionsDoNotMatch()
        {
            var facts = RelayMessageFacts.ForComposedMessage("Admin <admin@company.test>");
            facts.SenderAddresses.Should().Equal("admin@company.test");

            var rules = new[]
            {
                Rule("ip", RelayRuleAction.FORWARD, RelayRuleScope.MANUAL, (RelayRuleConditionType.SOURCE_IP, "0.0.0.0/0")),
                Rule("sender", RelayRuleAction.FORWARD, RelayRuleScope.MANUAL, (RelayRuleConditionType.SENDER_DOMAIN, "company.test")),
            };
            var decision = RelayRuleEngine.Decide(rules, facts, "Boss <boss@customer.test>", RelayMode.Manual);
            decision.Rule.Name.Should().Be("sender");
            decision.Targets.Should().Equal("boss@customer.test");
        }
    }
}
