using System.Net;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Listeners;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>Etap 11a (ADR-030): parsowanie adresów listenerów i wykrywanie konfliktów portów.</summary>
    public class ListenerAddressTests
    {
        [Theory]
        [InlineData("127.0.0.1", "127.0.0.1")]
        [InlineData(" 0.0.0.0 ", "0.0.0.0")]
        [InlineData("::", "::")]
        [InlineData("[::1]", "::1")]
        [InlineData("::ffff:10.0.0.5", "10.0.0.5")]
        [InlineData("FE80::1", "fe80::1")]
        public void TryParse_AcceptsIpLiterals_AndCanonicalises(string input, string expected)
        {
            ListenerAddress.TryParse(input, out IPAddress address).Should().BeTrue();
            address.ToString().Should().Be(expected);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("localhost")]
        [InlineData("*")]
        [InlineData("10.1")]
        [InlineData("1")]
        [InlineData("300.1.1.1")]
        [InlineData("127.0.0.1:25")]
        public void TryParse_RejectsNonLiterals(string input)
        {
            ListenerAddress.TryParse(input, out _).Should().BeFalse();
        }

        [Theory]
        [InlineData("127.0.0.1", 2525, "127.0.0.1", 2525, true)]
        [InlineData("127.0.0.1", 2525, "127.0.0.1", 2526, false)]
        [InlineData("0.0.0.0", 25, "192.168.1.5", 25, true)]
        [InlineData("::", 25, "127.0.0.1", 25, true)]
        [InlineData("192.168.1.5", 25, "192.168.1.6", 25, false)]
        [InlineData("::1", 25, "127.0.0.1", 25, true)]
        [InlineData("127.0.0.1", 25, "127.0.0.2", 25, false)]
        [InlineData("::ffff:192.168.1.5", 25, "192.168.1.5", 25, true)]
        [InlineData("0.0.0.0", 0, "0.0.0.0", 0, false)]
        public void Overlaps(string a, int portA, string b, int portB, bool expected)
        {
            ListenerAddress.Overlaps(IPAddress.Parse(a), portA, IPAddress.Parse(b), portB).Should().Be(expected);
            ListenerAddress.Overlaps(IPAddress.Parse(b), portB, IPAddress.Parse(a), portA).Should().Be(expected, "konflikt jest symetryczny");
        }

        [Fact]
        public void FormatEndpoint_BracketsIpv6()
        {
            ListenerAddress.FormatEndpoint(IPAddress.IPv6Loopback, 25).Should().Be("[::1]:25");
            ListenerAddress.FormatEndpoint(IPAddress.Loopback, 2525).Should().Be("127.0.0.1:2525");
        }

        [Fact]
        public void DefaultListeners_FollowUpstreamAddressRules()
        {
            var o = new Huherko.FakeSmtp.Server.Settings.ServerOptions { AllowRemoteConnections = true, DisableIPv6 = false };
            DefaultListeners.EffectiveAddress(o).Should().Be(IPAddress.IPv6Any);
            DefaultListeners.EffectiveAddress(o with { AllowRemoteConnections = false }).Should().Be(IPAddress.IPv6Loopback);
            DefaultListeners.EffectiveAddress(o with { DisableIPv6 = true }).Should().Be(IPAddress.Any);
            DefaultListeners.EffectiveAddress(o with { DisableIPv6 = true, AllowRemoteConnections = false }).Should().Be(IPAddress.Loopback);
            DefaultListeners.EffectiveAddress(o with { BindAddress = "10.0.0.7" }).Should().Be(IPAddress.Parse("10.0.0.7"));

            DefaultListeners.All(o with { ImapPort = null, Pop3Port = 110 }).Should().HaveCount(2, "bez portu IMAP nie ma listenera IMAP");
        }
    }
}
