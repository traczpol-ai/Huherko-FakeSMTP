using System;
using System.Linq;
using System.Net;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>Etap 11a (GAP wym. 33, ADR-030): walidacja listenera przed zmianą.</summary>
    public class ListenerValidatorTests
    {
        private readonly FakeLocalAddresses addresses = new();
        private readonly ServerOptions options = new() { Port = 25, ImapPort = 143, Pop3Port = 110, AllowRemoteConnections = true, DisableIPv6 = false };

        private (System.Collections.Generic.IDictionary<string, string[]> Errors, ListenerSpec Spec) Validate(ListenerInput input, params ListenerSpec[] others) =>
            new ListenerValidator(addresses).Validate(input, Guid.NewGuid(), DefaultListeners.All(options).Concat(others), options, 1);

        private static ListenerInput Input(string address = "127.0.0.1", int? port = 2525, string name = "Submission", string protocol = "smtp",
            string tls = null, bool? enabled = null) =>
            new() { Name = name, Protocol = protocol, BindAddress = address, Port = port, TlsMode = tls, Enabled = enabled };

        [Fact]
        public void ValidInput_IsNormalised()
        {
            var (errors, spec) = Validate(Input(address: " 192.0.2.10 ", tls: "starttls", name: "  Partner relay "));
            errors.Should().BeEmpty();
            spec.Name.Should().Be("Partner relay");
            spec.Protocol.Should().Be(ListenerProtocol.SMTP);
            spec.BindAddress.Should().Be(IPAddress.Parse("192.0.2.10"));
            spec.TlsMode.Should().Be(TlsMode.StartTls);
            spec.Enabled.Should().BeTrue();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(65536)]
        [InlineData(null)]
        public void Port_MustBeInRange(int? port)
        {
            Validate(Input(port: port)).Errors.Should().ContainKey("port");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(65535)]
        public void Port_BoundsAreAccepted(int port)
        {
            Validate(Input(port: port)).Errors.Should().BeEmpty();
        }

        [Theory]
        [InlineData("203.0.113.9")]   // nie należy do maszyny
        [InlineData("localhost")]
        [InlineData("")]
        [InlineData("10.1")]
        public void BindAddress_MustBeLocalLiteral(string address)
        {
            Validate(Input(address: address)).Errors.Should().ContainKey("bindAddress");
        }

        [Theory]
        [InlineData("0.0.0.0")]
        [InlineData("::")]
        [InlineData("127.0.0.5")]
        [InlineData("::1")]
        public void BindAddress_WildcardAndLoopbackAreAlwaysLocal(string address)
        {
            Validate(Input(address: address, port: 2600)).Errors.Should().BeEmpty();
        }

        [Fact]
        public void Ipv6_RejectedWhenDisabledOrUnavailable()
        {
            addresses.IPv6 = false;
            Validate(Input(address: "::1")).Errors["bindAddress"][0].Should().Contain("not available");

            addresses.IPv6 = true;
            var (errors, _) = new ListenerValidator(addresses).Validate(Input(address: "::1"), Guid.NewGuid(), Array.Empty<ListenerSpec>(),
                options with { DisableIPv6 = true }, 1);
            errors["bindAddress"][0].Should().Contain("DisableIPv6");
        }

        [Theory]
        [InlineData(25)]   // domyślny SMTP na :: (dual-mode)
        [InlineData(143)]  // domyślny IMAP
        [InlineData(110)]  // domyślny POP3
        public void ConflictsWithDefaultListenersFromSettings(int port)
        {
            var errors = Validate(Input(port: port)).Errors;
            errors.Should().ContainKey("port");
            errors["port"][0].Should().Contain("Default");
        }

        [Fact]
        public void ConflictsWithOtherListener_OnlyWhenBothEnabledAndAddressesOverlap()
        {
            var other = new ListenerSpec
            {
                Id = Guid.NewGuid(), Name = "Other", Protocol = ListenerProtocol.SMTP, BindAddress = IPAddress.Parse("192.0.2.10"),
                EffectiveAddress = IPAddress.Parse("192.0.2.10"), Port = 2525, Enabled = true,
            };
            Validate(Input(address: "192.0.2.10"), other).Errors["port"][0].Should().Contain("Other");
            Validate(Input(address: "0.0.0.0"), other).Errors.Should().ContainKey("port", "wildcard koliduje z każdym adresem");
            Validate(Input(address: "127.0.0.1"), other).Errors.Should().BeEmpty("inne adresy na tym samym porcie nie kolidują");
            Validate(Input(address: "192.0.2.10"), other with { Enabled = false }).Errors.Should().BeEmpty("wyłączony listener nie trzyma portu");
            Validate(Input(address: "192.0.2.10", enabled: false), other).Errors.Should().BeEmpty("wyłączany listener też nie");
        }

        [Fact]
        public void Name_RequiredAndUniqueCaseInsensitive_IncludingDefaultNames()
        {
            var other = new ListenerSpec { Id = Guid.NewGuid(), Name = "Partner", Protocol = ListenerProtocol.SMTP, BindAddress = IPAddress.Loopback, Port = 3000, Enabled = true };
            Validate(Input(name: " ")).Errors.Should().ContainKey("name");
            Validate(Input(name: "PARTNER"), other).Errors.Should().ContainKey("name");
            Validate(Input(name: "default smtp")).Errors.Should().ContainKey("name");
            Validate(Input(name: new string('x', 65))).Errors.Should().ContainKey("name");
            Validate(Input(name: "a\u0001b")).Errors.Should().ContainKey("name");
        }

        [Theory]
        [InlineData("IMAP", ListenerProtocol.IMAP)]
        [InlineData("pop3", ListenerProtocol.POP3)]
        public void ImapAndPop3_AreSupported(string protocol, ListenerProtocol expected)
        {
            var (errors, spec) = Validate(Input(protocol: protocol, port: 1143));
            errors.Should().BeEmpty();
            spec.Protocol.Should().Be(expected);
        }

        /// <summary>ADR-099: IMAP and POP3 are encrypted unless the administrator asks for None.</summary>
        [Theory]
        [InlineData("SMTP", null, TlsMode.None)]
        [InlineData("IMAP", null, TlsMode.StartTls)]
        [InlineData("POP3", "", TlsMode.StartTls)]
        [InlineData("IMAP", "None", TlsMode.None)]
        [InlineData("POP3", "ImplicitTls", TlsMode.ImplicitTls)]
        public void MissingTlsMode_EncryptsMailProtocols(string protocol, string tls, TlsMode expected)
        {
            var (errors, spec) = Validate(Input(protocol: protocol, port: 1143, tls: tls));
            errors.Should().BeEmpty();
            spec.TlsMode.Should().Be(expected);
        }

        [Theory]
        [InlineData("FTP", "protocol")]
        [InlineData("1", "protocol")]
        [InlineData(null, "protocol")]
        public void Protocol_Invalid(string protocol, string field)
        {
            Validate(Input(protocol: protocol)).Errors.Should().ContainKey(field);
        }

        [Theory]
        [InlineData("SSL")]
        [InlineData("2")]
        public void TlsMode_Invalid(string tls)
        {
            Validate(Input(tls: tls)).Errors.Should().ContainKey("tlsMode");
        }
    }
}
