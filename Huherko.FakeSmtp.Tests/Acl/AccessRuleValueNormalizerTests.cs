using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>Walidacja i normalizacja wartości reguł ACL (etap 5c, ADR-022).</summary>
    public class AccessRuleValueNormalizerTests
    {
        [Theory]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, " <Alice@Example.COM> ", "alice@example.com")]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, "user@xn--bcher-kva.example", "user@bücher.example")]
        [InlineData(AccessRuleType.ENVELOPE_SENDER, "Bounce@Example.ORG", "bounce@example.org")]
        [InlineData(AccessRuleType.HEADER_FROM, "Sender@Example.ORG", "sender@example.org")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "Example.COM.", "example.com")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "@example.com", "example.com")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "XN--BCHER-KVA.example", "bücher.example")]
        [InlineData(AccessRuleType.SOURCE_IP, "::ffff:192.0.2.10", "192.0.2.10")]
        [InlineData(AccessRuleType.SOURCE_IP, "2001:DB8::0001", "2001:db8::1")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.0/8", "10.0.0.0/8")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "::ffff:192.168.1.0/24", "192.168.1.0/24")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "2001:DB8::/32", "2001:db8::/32")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "0.0.0.0/0", "0.0.0.0/0")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "2525", "2525")]
        [InlineData(AccessRuleType.SMTP_LISTENER, " 10.0.0.5:2525 ", "10.0.0.5:2525")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "[::FFFF:10.0.0.5]:25", "10.0.0.5:25")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "[2001:DB8::1]:25", "[2001:db8::1]:25")]
        public void TryNormalize_ValidValue_ReturnsCanonicalForm(AccessRuleType type, string raw, string expected)
        {
            AccessRuleValueNormalizer.TryNormalize(type, raw, out string normalized, out string error).Should().BeTrue(error);
            normalized.Should().Be(expected);
            AccessRuleValueNormalizer.NormalizeOrNull(type, normalized).Should().Be(expected, "normalizacja jest idempotentna");
        }

        [Theory]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, "")]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, "   ")]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, "postmaster")]
        [InlineData(AccessRuleType.RECIPIENT_EMAIL, "a@x.com, b@x.com")]
        [InlineData(AccessRuleType.ENVELOPE_SENDER, "no spaces@example.com")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "user@example.com")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "exa mple.com")]
        [InlineData(AccessRuleType.SENDER_DOMAIN, "example.com/24")]
        [InlineData(AccessRuleType.SOURCE_IP, "10.0.0.0/8")]
        [InlineData(AccessRuleType.SOURCE_IP, "not-an-ip")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.1")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.5/8")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.0/33")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "2001:db8::/129")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.0/-1")]
        [InlineData(AccessRuleType.SOURCE_IP_SUBNET, "10.0.0.0/8/8")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "0")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "65536")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "2001:db8::1:25")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "host.example:25")]
        [InlineData(AccessRuleType.SMTP_LISTENER, "10.0.0.5:")]
        [InlineData((AccessRuleType)99, "x")]
        public void TryNormalize_InvalidValue_IsRejectedWithMessage(AccessRuleType type, string raw)
        {
            AccessRuleValueNormalizer.TryNormalize(type, raw, out string normalized, out string error).Should().BeFalse();
            normalized.Should().BeNull();
            error.Should().NotBeNullOrWhiteSpace();
        }

        [Fact]
        public void Subnet_WithHostBits_ErrorSuggestsNetwork()
        {
            AccessRuleValueNormalizer.TryNormalize(AccessRuleType.SOURCE_IP_SUBNET, "192.168.1.77/24", out _, out string error);
            error.Should().Contain("192.168.1.0/24");
        }

        [Theory]
        [InlineData("192.0.2.0/24", "192.0.2.0", "192.0.2.255")]
        [InlineData("10.0.0.0/8", "10.0.0.0", "10.255.255.255")]
        [InlineData("192.0.2.7/32", "192.0.2.7", "192.0.2.7")]
        [InlineData("2001:db8::/32", "2001:db8::", "2001:db8:ffff:ffff:ffff:ffff:ffff:ffff")]
        public void ToByteRange_ReturnsBoundsInClientAddressBytesSpace(string subnet, string first, string last)
        {
            IpByteRange range = AccessRuleValueNormalizer.ToByteRange(subnet);
            range.Start.Should().Equal(AclAddressNormalizer.IpToBytes(System.Net.IPAddress.Parse(first)));
            range.End.Should().Equal(AclAddressNormalizer.IpToBytes(System.Net.IPAddress.Parse(last)));
        }
    }
}
