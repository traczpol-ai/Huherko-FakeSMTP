using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using LumiSoft.Net.IMAP;
using LumiSoft.Net.IMAP.Server;
using LumiSoft.Net.Mail;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 8 (ADR-025). Wcześniej (etap 2) <c>ImapServer.SessionHandler.Session_Fetch</c> szukał
    /// wiadomości po ID w <c>IMessagesRepository.GetAllMessages()</c>, bez sprawdzenia mailboxa i folderu sesji, a sesja
    /// nieuwierzytelniona dostawała dane z dowolnego mailboxa. Teraz FETCH sprawdza każde ID ponownie w widoku sesji:
    /// zakres ACL dla User, mailbox i folder sesji dla Administratora, nic bez logowania.
    ///
    /// Test woła prywatne handlery przez refleksję (LumiSoft nie pozwala klientowi IMAP podać GUID-a wiadomości),
    /// więc sprawdza samą obronę w FETCH, niezależnie od listy wiadomości z SELECT. Scenariusze protokołu z klientem
    /// IMAP: <c>Acl/ImapAclTests</c> i E2E <c>E2ETests_ImapAcl</c>.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 8")]
    [Trait(SecurityGapTraits.GapRequirement, "24")]
    public class ImapFetchIgnoresMailboxTests : IDisposable
    {
        private const string AlicePassword = "Imap-Pass-Zielony-2026";
        private const string AdminPassword = "Imap-Pass-Czerwony-2026";

        private static readonly Type HandlerType = typeof(ImapServer).GetNestedType("SessionHandler", BindingFlags.NonPublic);

        private readonly ImapAclHarness harness = new ImapAclHarness();
        private readonly List<Mail_Message> fetched = new List<Mail_Message>();

        public void Dispose() => harness.Dispose();

        // Sygnatura (object, EventArgs) pasuje kontrawariantnie do EventHandler<IMAP_e_Fetch.e_NewMessageData>.
        private void CaptureNewMessageData(object sender, EventArgs e)
        {
            var data = (Mail_Message)e.GetType().GetProperty("MessageData").GetValue(e);
            if (data != null)
            {
                fetched.Add(data);
            }
        }

        private (IMAP_Session Session, object Handler) NewSession()
        {
            var session = new IMAP_Session();
            var handler = Activator.CreateInstance(HandlerType, session, null, new TestOptionsMonitor<ServerOptions>(harness.Options),
                harness.ScopeFactory, null);
            return (session, handler);
        }

        private static bool Login(IMAP_Session session, object handler, string user, string password)
        {
            var login = (IMAP_e_Login)Activator.CreateInstance(typeof(IMAP_e_Login), BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: new object[] { user, password }, culture: null);
            HandlerType.GetMethod("Session_Login", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(handler, new object[] { session, login });
            return login.IsAuthenticated;
        }

        private string[] Fetch(IMAP_Session session, object handler, params Guid[] ids)
        {
            fetched.Clear();
            var infos = ids.Select((id, i) => new IMAP_MessageInfo(id.ToString(), i + 1, Array.Empty<string>(), 10, DateTime.UtcNow)).ToArray();
            var fetchArgs = (IMAP_e_Fetch)Activator.CreateInstance(
                typeof(IMAP_e_Fetch),
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                args: new object[] { infos, IMAP_Fetch_DataType.FullMessage, new IMAP_r_ServerStatus("A1", "OK", "FETCH completed") },
                culture: null);

            var newMessageDataEvent = typeof(IMAP_e_Fetch).GetEvent("NewMessageData", BindingFlags.Instance | BindingFlags.NonPublic);
            var captureMethod = typeof(ImapFetchIgnoresMailboxTests).GetMethod(nameof(CaptureNewMessageData), BindingFlags.Instance | BindingFlags.NonPublic);
            newMessageDataEvent.GetAddMethod(true).Invoke(fetchArgs, new object[] { Delegate.CreateDelegate(newMessageDataEvent.EventHandlerType, this, captureMethod) });

            HandlerType.GetMethod("Session_Fetch", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(handler, new object[] { session, fetchArgs });
            return fetched.Select(m => m.Subject).OrderBy(s => s).ToArray();
        }

        [Fact]
        public async Task ImapFetch_WithoutLogin_ReturnsNothing()
        {
            Guid bobs = await harness.World.AddMessage("bob-secret", new[] { "bob@example.test" }, "BobBox");
            var (session, handler) = NewSession();

            Fetch(session, handler, bobs).Should().BeEmpty();
        }

        [Fact]
        public async Task ImapFetch_ForUser_ReturnsOnlyMessagesInAclScope()
        {
            var alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.test"));
            harness.World.SetPassword(alice.Id, AlicePassword);
            Guid bobs = await harness.World.AddMessage("bob-secret", new[] { "bob@example.test" }, "BobBox");
            Guid alices = await harness.World.AddMessage("alice-own", new[] { "alice@example.test" }, "AliceBox");

            var (session, handler) = NewSession();
            Login(session, handler, "alice", AlicePassword).Should().BeTrue();

            Fetch(session, handler, bobs).Should().BeEmpty();
            Fetch(session, handler, bobs, alices).Should().Equal("alice-own");
        }

        [Fact]
        public async Task ImapFetch_ForAdministrator_IsLimitedToSessionMailboxAndFolder()
        {
            var admin = harness.World.CreateUser("admin", Role.AdministratorId);
            harness.World.SetPassword(admin.Id, AdminPassword);
            Guid otherMailbox = await harness.World.AddMessage("bob-secret", new[] { "bob@example.test" }, "BobBox");
            Guid otherFolder = await harness.World.AddMessage("in-sent", new[] { "x@example.test" }, "Default", MailboxFolder.SENT);
            Guid inbox = await harness.World.AddMessage("in-inbox", new[] { "x@example.test" });

            var (session, handler) = NewSession();
            Login(session, handler, "admin", AdminPassword).Should().BeTrue();

            // Bez SELECT: folder sesji = INBOX mailboxa Default.
            Fetch(session, handler, otherMailbox, otherFolder, inbox).Should().Equal("in-inbox");
        }
    }
}
