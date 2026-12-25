using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using MailKit.Security;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>
    /// Etap 11b (GAP wym. 32–34, 38, ADR-031) na prawdziwych serwerach IMAP (LumiSoft) i POP3 z bazą: dodatkowy port
    /// działa z tym samym logowaniem i ACL co domyślny, zajęty port = błąd bez zapisu, zmiana portu z rollbackiem,
    /// TLS per listener (STARTTLS i implicit TLS), stop serwera zamyka wszystkie porty, zapisany listener startuje z serwerem.
    /// </summary>
    public class ImapPop3ListenerIntegrationTests
    {
        private const string Password = "Listener-Haslo-Zielone-2026";

        private static ListenerInput Input(string protocol, int port, string name = "Extra", string tls = "None") =>
            new() { Name = name, Protocol = protocol, BindAddress = "127.0.0.1", Port = port, TlsMode = tls };

        private static void Seed(AclWorld world)
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            world.SetPassword(alice.Id, Password);
            world.AddMessage("for-alice", new[] { "alice@example.com" }).GetAwaiter().GetResult();
            world.AddMessage("for-bob", new[] { "bob@example.com" }).GetAwaiter().GetResult();
        }

        private static string[] ImapSubjects(int port, SecureSocketOptions security = SecureSocketOptions.None)
        {
            using var client = new ImapClient();
            client.ServerCertificateValidationCallback = (s, c, h, e) => true;
            client.CheckCertificateRevocation = false;
            client.Connect("127.0.0.1", port, security);
            client.Authenticate("alice", Password);
            client.Inbox.Open(FolderAccess.ReadOnly);
            var uids = client.Inbox.Search(MailKit.Search.SearchQuery.All);
            string[] subjects = client.Inbox.Fetch(uids, MessageSummaryItems.Envelope).Select(m => m.Envelope.Subject).ToArray();
            client.Disconnect(true);
            return subjects;
        }

        private static string[] Pop3Subjects(int port, SecureSocketOptions security = SecureSocketOptions.None)
        {
            using var client = new Pop3Client();
            client.ServerCertificateValidationCallback = (s, c, h, e) => true;
            client.CheckCertificateRevocation = false;
            client.Connect("127.0.0.1", port, security);
            client.Authenticate("alice", Password);
            string[] subjects = Enumerable.Range(0, client.Count).Select(i => client.GetMessage(i).Subject).ToArray();
            client.Disconnect(true);
            return subjects;
        }

        [Fact]
        public async Task Imap_SecondPort_ServesSameAclView_AndRollbackOnBusyPort()
        {
            using var harness = new ImapAclHarness(o => o.Pop3Port = null);
            Seed(harness.World);
            int extra = ListenerTestPorts.Free();

            var created = await harness.Listeners.CreateAsync(Input("IMAP", extra));
            created.Succeeded.Should().BeTrue(created.Message);
            created.Listener.Protocol.Should().Be("IMAP");

            ImapSubjects(harness.Port).Should().Equal("for-alice");
            ImapSubjects(extra).Should().Equal("for-alice");

            var states = await harness.Listeners.GetStatesAsync();
            states.Single(s => s.Id == DefaultListeners.ImapId).Status.Should().Be("Running");
            states.Single(s => s.Id == created.Listener.Id).ListeningEndpoints.Should().Equal($"127.0.0.1:{extra}");

            using var occupied = ListenerTestPorts.Occupy(out int busy);
            var toBusy = await harness.Listeners.UpdateAsync(created.Listener.Id, Input("IMAP", busy));
            toBusy.Error.Should().Be(ListenerOperationError.StartFailed);
            toBusy.RolledBack.Should().BeTrue();
            occupied.Stop();
            ImapSubjects(extra).Should().Equal("for-alice");

            (await harness.Listeners.DeleteAsync(created.Listener.Id, null)).Succeeded.Should().BeTrue();
            ListenerTestPorts.Accepts(extra).Should().BeFalse();
            ListenerTestPorts.Accepts(harness.Port).Should().BeTrue();
        }

        [Theory]
        [InlineData("StartTls")]
        [InlineData("ImplicitTls")]
        public async Task Imap_ExtraListener_SupportsTls(string tls)
        {
            using var harness = new ImapAclHarness(o => o.Pop3Port = null);
            Seed(harness.World);
            int extra = ListenerTestPorts.Free();

            var created = await harness.Listeners.CreateAsync(Input("IMAP", extra, tls: tls));
            created.Succeeded.Should().BeTrue(created.Message);

            ImapSubjects(extra, tls == "StartTls" ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect).Should().Equal("for-alice");
        }

        [Fact]
        public async Task Imap_StopClosesAllPorts_AndSavedListenerStartsWithServer()
        {
            using var harness = new ImapAclHarness(o => o.Pop3Port = null);
            Seed(harness.World);
            int extra = ListenerTestPorts.Free();
            (await harness.Listeners.CreateAsync(Input("IMAP", extra))).Succeeded.Should().BeTrue();

            harness.Listeners.StopProtocol(ListenerProtocol.IMAP);
            ListenerTestPorts.Accepts(extra).Should().BeFalse();
            ListenerTestPorts.Accepts(harness.Port).Should().BeFalse();

            harness.Listeners.StartProtocol(ListenerProtocol.IMAP);
            ImapSubjects(extra).Should().Equal("for-alice");
            ImapSubjects(harness.Port).Should().Equal("for-alice");
        }

        [Fact]
        public async Task Pop3_SecondPort_ServesSameAclView_AndOwnTlsMode()
        {
            using var harness = new Pop3AclHarness(o => o.ImapPort = null);
            Seed(harness.World);
            int plain = ListenerTestPorts.Free();
            int tls = ListenerTestPorts.Free();

            (await harness.Listeners.CreateAsync(Input("POP3", plain, "Plain"))).Succeeded.Should().BeTrue();
            var secure = await harness.Listeners.CreateAsync(Input("pop3", tls, "Secure", "ImplicitTls"));
            secure.Succeeded.Should().BeTrue(secure.Message);

            Pop3Subjects(harness.Port).Should().Equal("for-alice");
            Pop3Subjects(plain).Should().Equal("for-alice");
            Pop3Subjects(tls, SecureSocketOptions.SslOnConnect).Should().Equal("for-alice");
            harness.Options.Pop3TlsMode.Should().Be(Huherko.FakeSmtp.Server.TlsMode.None, "tryb TLS listenera nie zmienia ustawień domyślnego");
        }

        [Fact]
        public async Task Pop3_BusyPort_NotSaved_SameEndpointChangeRollsBack()
        {
            using var harness = new Pop3AclHarness(o => o.ImapPort = null);
            Seed(harness.World);

            using (ListenerTestPorts.Occupy(out int busy).AsDisposable(out var occupied))
            {
                var result = await harness.Listeners.CreateAsync(Input("POP3", busy));
                result.Error.Should().Be(ListenerOperationError.StartFailed);
                (await harness.Listeners.GetStatesAsync()).Should().NotContain(s => s.Name == "Extra");
            }

            int port = ListenerTestPorts.Free();
            var created = await harness.Listeners.CreateAsync(Input("POP3", port));
            // Zmiana na STARTTLS na tym samym porcie: stop → start; działa i zachowuje ACL.
            var updated = await harness.Listeners.UpdateAsync(created.Listener.Id, Input("POP3", port, tls: "StartTls"));
            updated.Succeeded.Should().BeTrue(updated.Message);
            Pop3Subjects(port, SecureSocketOptions.StartTls).Should().Equal("for-alice");

            harness.Listeners.StopProtocol(ListenerProtocol.POP3);
            ListenerTestPorts.Accepts(port).Should().BeFalse();
            ListenerTestPorts.Accepts(harness.Port).Should().BeFalse();
        }
    }

    internal static class TcpListenerDisposable
    {
        public static IDisposable AsDisposable(this System.Net.Sockets.TcpListener listener, out System.Net.Sockets.TcpListener same)
        {
            same = listener;
            return new Stopper(listener);
        }

        private sealed class Stopper : IDisposable
        {
            private readonly System.Net.Sockets.TcpListener listener;
            public Stopper(System.Net.Sockets.TcpListener listener) => this.listener = listener;
            public void Dispose() => listener.Stop();
        }
    }
}
