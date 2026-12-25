using System.Linq;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>
    /// Regresja: domyślny listener IMAP (ImapPort) nie miał własnego trybu TLS i zawsze był jawny, więc klient łączący się
    /// przez IMAPS (993) albo STARTTLS dostawał zerwane połączenie. Teraz ImapTlsMode działa jak Pop3TlsMode.
    /// </summary>
    public class ImapDefaultListenerTlsTests
    {
        private const string Password = "Listener-Haslo-Zielone-2026";

        private static void Seed(AclWorld world)
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            world.SetPassword(alice.Id, Password);
            world.AddMessage("for-alice", new[] { "alice@example.com" }).GetAwaiter().GetResult();
            world.AddMessage("for-bob", new[] { "bob@example.com" }).GetAwaiter().GetResult();
        }

        [Fact]
        public void DefaultSpec_UsesImapTlsMode()
        {
            DefaultListeners.Imap(new Huherko.FakeSmtp.Server.Settings.ServerOptions { ImapPort = 993, ImapTlsMode = TlsMode.ImplicitTls })
                .TlsMode.Should().Be(TlsMode.ImplicitTls);
            DefaultListeners.Imap(new Huherko.FakeSmtp.Server.Settings.ServerOptions()).TlsMode.Should().Be(TlsMode.StartTls, "ADR-099: encrypted by default");
            DefaultListeners.Pop3(new Huherko.FakeSmtp.Server.Settings.ServerOptions()).TlsMode.Should().Be(TlsMode.StartTls);
            DefaultListeners.Smtp(new Huherko.FakeSmtp.Server.Settings.ServerOptions()).TlsMode.Should().Be(TlsMode.None);
        }

        [Theory]
        [InlineData(TlsMode.ImplicitTls, SecureSocketOptions.SslOnConnect, false)]
        [InlineData(TlsMode.ImplicitTls, SecureSocketOptions.SslOnConnect, true)]
        [InlineData(TlsMode.StartTls, SecureSocketOptions.StartTls, false)]
        [InlineData(TlsMode.StartTls, SecureSocketOptions.StartTls, true)]
        public void DefaultListener_SupportsTls_LoginAndPlain_ListAndFetch(TlsMode mode, SecureSocketOptions security, bool plainMechanism)
        {
            using var harness = new ImapAclHarness(o => { o.Pop3Port = null; o.ImapTlsMode = mode; });
            Seed(harness.World);

            using var client = new ImapClient();
            client.ServerCertificateValidationCallback = (s, c, h, e) => true;
            client.CheckCertificateRevocation = false;
            client.Connect("127.0.0.1", harness.Port, security);
            client.IsSecure.Should().BeTrue();
            if (plainMechanism)
            {
                client.Authenticate(new SaslMechanismPlain("alice", Password));
            }
            else
            {
                client.AuthenticationMechanisms.Clear();
                client.Authenticate("alice", Password);
            }

            client.GetFolders(client.PersonalNamespaces[0]).Should().NotBeNull();
            client.Inbox.Open(FolderAccess.ReadOnly);
            var uids = client.Inbox.Search(MailKit.Search.SearchQuery.All);
            var summaries = client.Inbox.Fetch(uids, MessageSummaryItems.Envelope);
            summaries.Select(m => m.Envelope.Subject).Should().Equal("for-alice");
            client.Inbox.GetMessage(uids[0]).Subject.Should().Be("for-alice");
            client.Disconnect(true);
        }

        [Fact]
        public void Plain_WrongPassword_IsRejectedOverTls()
        {
            using var harness = new ImapAclHarness(o => { o.Pop3Port = null; o.ImapTlsMode = TlsMode.ImplicitTls; });
            Seed(harness.World);
            using var client = new ImapClient();
            client.ServerCertificateValidationCallback = (s, c, h, e) => true;
            client.Connect("127.0.0.1", harness.Port, SecureSocketOptions.SslOnConnect);
            client.AuthenticationMechanisms.Should().Contain("PLAIN");
            var act = () => client.Authenticate(new SaslMechanismPlain("alice", "zle-haslo"));
            act.Should().Throw<AuthenticationException>();
            client.IsAuthenticated.Should().BeFalse();
        }
    }
}
