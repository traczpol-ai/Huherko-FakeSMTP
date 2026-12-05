using System;
using System.Linq;
using System.Net;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Acl;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>Normalizacja adresów, domen i IP dla pól ACL (etap 5a, ADR-021).</summary>
    public class AclAddressNormalizerTests
    {
        [Theory]
        [InlineData("User@Example.COM", "user@example.com", "example.com")]
        [InlineData("  <User@Example.COM>  ", "user@example.com", "example.com")]
        [InlineData("user@xn--bcher-kva.example", "user@bücher.example", "bücher.example")]
        [InlineData("user@BÜCHER.Example.", "user@bücher.example", "bücher.example")]
        [InlineData("@relay1.example,@relay2.example:User@Example.com", "user@example.com", "example.com")]
        [InlineData("\"quoted\"@example.com", "\"quoted\"@example.com", "example.com")]
        [InlineData("user@[192.0.2.1]", "user@[192.0.2.1]", "[192.0.2.1]")]
        public void Normalize_ReturnsLowerCaseAddressAndUnicodeDomain(string raw, string address, string domain)
        {
            NormalizedAddress result = AclAddressNormalizer.Normalize(raw);

            result.Should().NotBeNull();
            result.Address.Should().Be(address);
            result.Domain.Should().Be(domain);
        }

        [Fact]
        public void Normalize_AddressWithoutDomain_KeepsAddressWithoutDomain()
        {
            AclAddressNormalizer.Normalize("PostMaster").Should().Be(new NormalizedAddress("postmaster", null));
        }

        [Fact]
        public void Normalize_UsesUnicodeNormalizationFormC()
        {
            string decomposed = "user@bücher.example";

            AclAddressNormalizer.Normalize(decomposed).Address.Should().Be("user@bücher.example");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("<>")]
        [InlineData("user@")]
        [InlineData("@example.com")]
        [InlineData("a b@example.com")]
        [InlineData("a@example.com, b@example.com")]
        [InlineData("a@exa\nmple.com")]
        public void Normalize_InvalidOrEmpty_ReturnsNull(string raw)
        {
            AclAddressNormalizer.Normalize(raw).Should().BeNull();
        }

        [Fact]
        public void Normalize_OverlongValue_ReturnsNull()
        {
            AclAddressNormalizer.Normalize(new string('a', 1000) + "@example.com").Should().BeNull();
        }

        [Theory]
        [InlineData("::ffff:192.0.2.1", "192.0.2.1")]
        [InlineData("192.0.2.1", "192.0.2.1")]
        [InlineData("2001:DB8::1", "2001:db8::1")]
        [InlineData("fe80::1%3", "fe80::1")]
        public void NormalizeIp_MapsIpv4MappedAndDropsScope(string raw, string expected)
        {
            AclAddressNormalizer.NormalizeIp(IPAddress.Parse(raw)).Should().Be(expected);
            AclAddressNormalizer.ParseIp(raw).ToString().Should().Be(expected);
        }

        [Fact]
        public void IpToBytes_Ipv4AndItsMappedForm_GiveSameSixteenBytes()
        {
            byte[] plain = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.1"));
            byte[] mapped = AclAddressNormalizer.IpToBytes(IPAddress.Parse("::ffff:192.0.2.1"));

            plain.Should().HaveCount(16);
            plain.Should().Equal(mapped);
            plain.Take(12).Should().Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff });
        }

        [Fact]
        public void IpToBytes_OrderMatchesAddressOrder_SoCidrRangeIsByteRange()
        {
            byte[] start = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.0"));
            byte[] inside = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.77"));
            byte[] end = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.255"));
            byte[] outside = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.3.0"));

            Compare(start, inside).Should().BeNegative();
            Compare(inside, end).Should().BeNegative();
            Compare(end, outside).Should().BeNegative();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not-an-ip")]
        public void ParseIp_Invalid_ReturnsNull(string raw)
        {
            AclAddressNormalizer.ParseIp(raw).Should().BeNull();
        }

        private static int Compare(byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b);
    }
}
