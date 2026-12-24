using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Diagnostics;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Retention;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>O5 (ADR-041): ostrzeżenie o IMAP/POP3 przyjmującym hasła bez TLS z sieci.</summary>
    public class PlaintextMailListenerCheckTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        [Theory]
        [InlineData("IMAP", "0.0.0.0", "None", false, true)]
        [InlineData("POP3", "::", "None", false, true)]
        [InlineData("IMAP", "192.0.2.10", "None", false, true)]
        [InlineData("IMAP", "127.0.0.1", "None", false, false)]
        [InlineData("POP3", "::1", "None", false, false)]
        [InlineData("IMAP", "0.0.0.0", "ImplicitTls", false, false)]
        [InlineData("IMAP", "0.0.0.0", "StartTls", false, false)]
        [InlineData("POP3", "0.0.0.0", "ImplicitTls", false, false)]
        [InlineData("POP3", "0.0.0.0", "StartTls", false, true)]
        [InlineData("POP3", "0.0.0.0", "StartTls", true, false)]
        [InlineData("SMTP", "0.0.0.0", "None", false, false)]
        public void DetectsPlaintextPasswordListeners(string protocol, string address, string tls, bool pop3Required,
            bool expected)
        {
            var options = new ServerOptions { Pop3SecureConnectionRequired = pop3Required };
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(protocol, address, tls, options).Should().Be(expected);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void ImapWithStartTls_IsPlaintextCapableUnlessSecureConnectionIsRequired(bool imapRequired, bool expected)
        {
            var options = new ServerOptions { ImapSecureConnectionRequired = imapRequired };
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork("IMAP", "0.0.0.0", "StartTls", options).Should().Be(expected);
        }

        [Fact]
        public void MailSecureConnectionDefaults_AreOn_AndAdministratorCanSwitchThemOff()
        {
            // Owner decision (round 5): clear-text IMAP/POP3 login is refused by default on listeners with TLS; the
            // administrator may turn it off (accepting the risk), which the diagnostics then report.
            var defaults = new ServerOptions();
            defaults.ImapSecureConnectionRequired.Should().BeTrue();
            defaults.Pop3SecureConnectionRequired.Should().BeTrue();

            defaults.ImapTlsMode.Should().Be(TlsMode.StartTls);
            defaults.Pop3TlsMode.Should().Be(TlsMode.StartTls);
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(DefaultListeners.Imap(defaults with { ImapPort = 1143 }), defaults).Should().BeFalse();
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(DefaultListeners.Pop3(defaults with { Pop3Port = 1110 }), defaults).Should().BeFalse();

            var accepted = defaults with { ImapSecureConnectionRequired = false, Pop3SecureConnectionRequired = false };
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork("IMAP", "0.0.0.0", "StartTls", defaults).Should().BeFalse();
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork("POP3", "0.0.0.0", "StartTls", defaults).Should().BeFalse();
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork("IMAP", "0.0.0.0", "StartTls", accepted).Should().BeTrue();
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork("POP3", "0.0.0.0", "StartTls", accepted).Should().BeTrue();
        }

        [Fact]
        public void SpecOverload_UsesEffectiveAddressOfDefaultListener()
        {
            var remote = new ServerOptions { ImapPort = 1143, ImapTlsMode = TlsMode.None, AllowRemoteConnections = true, DisableIPv6 = true };
            var local = new ServerOptions { ImapPort = 1143, ImapTlsMode = TlsMode.None, AllowRemoteConnections = false, DisableIPv6 = true };

            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(DefaultListeners.Imap(remote), remote).Should().BeTrue();
            PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(DefaultListeners.Imap(local), local).Should().BeFalse();
            PlaintextMailListenerCheck.Warning(DefaultListeners.Imap(remote)).Should().Contain("Default IMAP").And.Contain("0.0.0.0:1143");
        }

        [Fact]
        public async Task Diagnostics_WarnOnlyAboutEnabledNetworkListenersWithoutTls()
        {
            var store = new InMemoryListenerStore();
            await store.AddAsync(Row("imap-open", "IMAP", "0.0.0.0", TlsMode.None));
            await store.AddAsync(Row("imap-local", "IMAP", "127.0.0.1", TlsMode.None));
            await store.AddAsync(Row("imap-tls", "IMAP", "0.0.0.0", TlsMode.ImplicitTls));
            await store.AddAsync(Row("pop3-off", "POP3", "0.0.0.0", TlsMode.None, enabled: false));
            var options = new ServerOptions { DisableIPv6 = true };
            var monitor = new TestOptionsMonitor<ServerOptions>(options);
            var addresses = new FakeLocalAddresses();
            var manager = new ListenerManager(store, monitor, new ListenerValidator(addresses), addresses);

            using var context = world.NewContext();
            var report = await new DiagnosticsService(context, monitor, new TestOptionsMonitor<RelayOptions>(new RelayOptions()),
                new RetentionStatus(), world.AuditLogFor(), manager).GetReportAsync();

            var plaintext = report.Warnings.Where(w => w.Contains("without TLS")).ToList();
            plaintext.Should().ContainSingle().Which.Should().Contain("imap-open");
        }

        private static Listener Row(string name, string protocol, string address, TlsMode tls, bool enabled = true) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Protocol = protocol,
            BindAddress = address,
            Port = ListenerTestPorts.Free(),
            TlsMode = tls,
            Enabled = enabled,
        };
    }
}
