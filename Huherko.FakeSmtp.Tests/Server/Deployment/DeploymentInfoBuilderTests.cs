using System;
using System.Linq;
using System.Text.Json;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Deployment;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Deployment
{
    /// <summary>Etap 12 (ADR-032): opis instalacji dla skryptów Windows (<c>--deployment-info</c>).</summary>
    public class DeploymentInfoBuilderTests
    {
        [Theory]
        [InlineData("http://127.0.0.1:5000", "http", "127.0.0.1", 5000, true, false, "127.0.0.1")]
        [InlineData("http://localhost:5000", "http", "localhost", 5000, true, false, null)]
        [InlineData("http://[::1]:8080/", "http", "::1", 8080, true, false, "::1")]
        [InlineData("http://*:5000", "http", "*", 5000, false, true, null)]
        [InlineData("http://+:80", "http", "+", 80, false, true, null)]
        [InlineData("http://0.0.0.0:5000", "http", "0.0.0.0", 5000, false, true, null)]
        [InlineData("http://[::]:5000", "http", "::", 5000, false, true, null)]
        [InlineData("https://fakesmtp.example.local", "https", "fakesmtp.example.local", 443, false, true, null)]
        [InlineData("http://192.168.10.5", "http", "192.168.10.5", 80, false, false, "192.168.10.5")]
        [InlineData("HTTP://10.0.0.1:81/fakesmtp", "http", "10.0.0.1", 81, false, false, "10.0.0.1")]
        public void ParseUrl_MatchesKestrelBindingRules(string url, string scheme, string host, int port, bool loopback,
            bool wildcard, string bindAddress)
        {
            DeploymentWebEndpoint endpoint = DeploymentInfoBuilder.ParseUrl(url);

            endpoint.Should().NotBeNull();
            endpoint.Scheme.Should().Be(scheme);
            endpoint.Host.Should().Be(host);
            endpoint.Port.Should().Be(port);
            endpoint.LoopbackOnly.Should().Be(loopback);
            endpoint.Wildcard.Should().Be(wildcard);
            endpoint.BindAddress.Should().Be(bindAddress);
        }

        [Theory]
        [InlineData("ftp://127.0.0.1:21")]
        [InlineData("127.0.0.1:5000")]
        [InlineData("http://127.0.0.1:99999")]
        [InlineData("http://[::1")]
        [InlineData("http://:5000")]
        public void ParseUrl_RejectsInvalidUrls(string url)
        {
            DeploymentInfoBuilder.ParseUrl(url).Should().BeNull();
        }

        [Fact]
        public void ParseUrls_SplitsOnSemicolon_AndSkipsInvalid()
        {
            var result = DeploymentInfoBuilder.ParseUrls(" http://127.0.0.1:5000 ; bad ;http://*:5001");

            result.Select(r => r.Port).Should().Equal(5000, 5001);
            DeploymentInfoBuilder.ParseUrls(null).Should().BeEmpty();
        }

        [Fact]
        public void Build_ListsDefaultListenersFromSettings_AndStoredListeners()
        {
            var options = new ServerOptions
            {
                Port = 25,
                ImapPort = 143,
                Pop3Port = 110,
                Pop3TlsMode = TlsMode.ImplicitTls,
                AllowRemoteConnections = true,
                DisableIPv6 = true,
            };
            var rows = new[]
            {
                new Listener { Id = Guid.NewGuid(), Name = "Extra SMTP", Protocol = "SMTP", BindAddress = "0.0.0.0", Port = 2525 },
                new Listener { Id = Guid.NewGuid(), Name = "Local IMAP TLS", Protocol = "IMAP", BindAddress = "127.0.0.1", Port = 993, TlsMode = TlsMode.ImplicitTls },
                new Listener { Id = Guid.NewGuid(), Name = "Disabled", Protocol = "POP3", BindAddress = "10.1.2.3", Port = 1110, Enabled = false },
                new Listener { Id = Guid.NewGuid(), Name = "Broken", Protocol = "NNTP", BindAddress = "0.0.0.0", Port = 119 },
            };

            DeploymentInfo info = DeploymentInfoBuilder.Build(options, new RelayOptions(), "http://127.0.0.1:5000", rows,
                bootstrapOpen: false, dataDir: @"C:\ProgramData\HuherkoFakeSMTP", settingsFile: @"C:\ProgramData\HuherkoFakeSMTP\appsettings.json",
                databasePath: @"C:\ProgramData\HuherkoFakeSMTP\database.db", bootstrapTokenFile: @"C:\ProgramData\HuherkoFakeSMTP\bootstrap-token.txt");

            info.Listeners.Select(l => (l.Name, l.Protocol, l.BindAddress, l.Port, l.Enabled, l.IsDefault, l.LoopbackOnly, l.Wildcard))
                .Should().Equal(
                    (DefaultListeners.SmtpName, "SMTP", "0.0.0.0", 25, true, true, false, true),
                    (DefaultListeners.ImapName, "IMAP", "0.0.0.0", 143, true, true, false, true),
                    (DefaultListeners.Pop3Name, "POP3", "0.0.0.0", 110, true, true, false, true),
                    ("Extra SMTP", "SMTP", "0.0.0.0", 2525, true, false, false, true),
                    ("Local IMAP TLS", "IMAP", "127.0.0.1", 993, true, false, true, false),
                    ("Disabled", "POP3", "10.1.2.3", 1110, false, false, false, false));
            info.Listeners.Single(l => l.Name == DefaultListeners.Pop3Name).TlsMode.Should().Be("ImplicitTls");
            info.Web.Single().LoopbackOnly.Should().BeTrue();
            info.BootstrapOpen.Should().BeFalse();
            info.RelayEnabled.Should().BeFalse();
        }

        [Fact]
        public void Build_DefaultAddressFollowsUpstreamRules()
        {
            var loopbackOnly = new ServerOptions { AllowRemoteConnections = false, DisableIPv6 = false, ImapPort = null, Pop3Port = null };
            var bound = new ServerOptions { BindAddress = "192.168.1.20", ImapPort = null, Pop3Port = null };

            DeploymentInfoBuilder.Build(loopbackOnly, null, null, null, true, "d", null, null, null)
                .Listeners.Single().Should().Match<DeploymentListener>(l => l.BindAddress == "::1" && l.LoopbackOnly && !l.Wildcard);
            DeploymentInfoBuilder.Build(bound, null, null, null, true, "d", null, null, null)
                .Listeners.Single().Should().Match<DeploymentListener>(l => l.BindAddress == "192.168.1.20" && !l.LoopbackOnly && !l.Wildcard);
        }

        [Fact]
        public void Json_UsesCamelCase_AndHasNoSecrets()
        {
            var options = new ServerOptions
            {
                ImapPort = null,
                Pop3Port = null,
                TlsCertificatePassword = "cert-secret",
                Users = new[] { new UserOptions { Username = "u", Password = "user-secret" } },
            };
            var relay = new RelayOptions { Enabled = true, Password = "relay-secret" };

            DeploymentInfo info = DeploymentInfoBuilder.Build(options, relay, "http://*:5000", null, true, "d", null, "d/database.db", "d/bootstrap-token.txt");
            string json = JsonSerializer.Serialize(info, DeploymentInfoSerializationContext.Default.DeploymentInfo);

            using JsonDocument doc = JsonDocument.Parse(json);
            doc.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(DeploymentInfo.CurrentSchemaVersion);
            doc.RootElement.GetProperty("bootstrapOpen").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("relayEnabled").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("listeners")[0].GetProperty("protocol").GetString().Should().Be("SMTP");
            doc.RootElement.GetProperty("web")[0].GetProperty("wildcard").GetBoolean().Should().BeTrue();
            json.Should().NotContain("secret");
        }
    }
}
