using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using LumiSoft.Net.IMAP;
using LumiSoft.Net.IMAP.Server;
using LumiSoft.Net.Mail;
using Microsoft.Extensions.DependencyInjection;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Settings;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// LUKA: ImapServer.SessionHandler.Session_Fetch wyszukuje wiadomość po ID w
    /// IMessagesRepository.GetAllMessages(), bez sprawdzenia, czy należy ona do mailboxa
    /// i folderu sesji. Dziś ID pochodzą z GetMessagesInfo (czyli z wybranego folderu),
    /// więc to jedyna linia obrony; sam FETCH jej nie egzekwuje.
    /// Docelowo (etap 8, FETCH przez scope ACL): wiadomość spoza mailboxa sesji nie jest zwracana.
    ///
    /// Test woła prywatny handler przez refleksję, bo LumiSoft nie pozwala klientowi IMAP
    /// podać GUID-a wiadomości wprost. Opisuje kod, nie scenariusz protokołu.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 8")]
    [Trait(SecurityGapTraits.GapRequirement, "24")]
    public class ImapFetchIgnoresMailboxTests
    {
        private readonly List<Mail_Message> fetched = new List<Mail_Message>();

        // Sygnatura (object, EventArgs) pasuje kontrawariantnie do EventHandler<IMAP_e_Fetch.e_NewMessageData>.
        private void CaptureNewMessageData(object sender, EventArgs e)
        {
            var data = (Mail_Message)e.GetType().GetProperty("MessageData").GetValue(e);
            if (data != null)
            {
                fetched.Add(data);
            }
        }

        [Fact]
        public void SecurityGap_ImapFetch_ReturnsMessageFromAnotherMailbox()
        {
            var bobMessage = new Message
            {
                Id = Guid.NewGuid(),
                To = "bob@example.test",
                Data = Encoding.ASCII.GetBytes("From: x@example.test\r\nTo: bob@example.test\r\nSubject: bob-secret\r\n\r\nbody of bob\r\n"),
                Mailbox = new Mailbox { Name = "BobBox" },
                MailboxFolder = new MailboxFolder { Name = MailboxFolder.INBOX },
            };

            var services = new ServiceCollection();
            services.AddScoped<IMessagesRepository>(_ => new TestMessagesRepository(bobMessage));
            var sp = services.BuildServiceProvider();

            // Sesja nieuwierzytelniona / alice: mailbox sesji to "Default" albo "AliceBox", nigdy "BobBox".
            var serverOptions = new ServerOptions
            {
                AuthenticationRequired = true,
                Users = new[]
                {
                    new UserOptions { Username = "alice", Password = "a", DefaultMailbox = "AliceBox" },
                    new UserOptions { Username = "bob", Password = "b", DefaultMailbox = "BobBox" },
                },
            };

            var session = new IMAP_Session();
            var handlerType = typeof(ImapServer).GetNestedType("SessionHandler", BindingFlags.NonPublic);
            Assert.NotNull(handlerType);
            var handler = Activator.CreateInstance(handlerType, session, null, new TestOptionsMonitor<ServerOptions>(serverOptions), sp.GetRequiredService<IServiceScopeFactory>(), null);

            var msgInfo = new IMAP_MessageInfo(bobMessage.Id.ToString(), 1, Array.Empty<string>(), bobMessage.Data.Length, DateTime.UtcNow);
            var fetchArgs = (IMAP_e_Fetch)Activator.CreateInstance(
                typeof(IMAP_e_Fetch),
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                args: new object[] { new[] { msgInfo }, IMAP_Fetch_DataType.FullMessage, new IMAP_r_ServerStatus("A1", "OK", "FETCH completed") },
                culture: null);

            var newMessageDataEvent = typeof(IMAP_e_Fetch).GetEvent("NewMessageData", BindingFlags.Instance | BindingFlags.NonPublic);
            var captureMethod = typeof(ImapFetchIgnoresMailboxTests).GetMethod(nameof(CaptureNewMessageData), BindingFlags.Instance | BindingFlags.NonPublic);
            newMessageDataEvent.GetAddMethod(true).Invoke(fetchArgs, new object[] { Delegate.CreateDelegate(newMessageDataEvent.EventHandlerType, this, captureMethod) });

            var sessionFetch = handlerType.GetMethod("Session_Fetch", BindingFlags.Instance | BindingFlags.NonPublic);
            sessionFetch.Invoke(handler, new object[] { session, fetchArgs });

            // OBECNIE: wiadomość z "BobBox" zostaje zwrócona sesji, która nie jest sesją boba.
            // DOCELOWO: fetched jest puste (FETCH filtruje przez mailbox/folder/ACL sesji).
            Assert.Single(fetched);
            Assert.Equal("bob-secret", fetched[0].Subject);
        }
    }
}
