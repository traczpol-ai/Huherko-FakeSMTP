using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using NSubstitute;
using Rnwood.Smtp4dev.Hubs;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// LUKA: NotificationsHub rozsyła zdarzenia (z nazwą mailboxa) do Clients.All,
    /// więc każdy podłączony klient dowiaduje się o ruchu w cudzych mailboxach.
    /// Docelowo (etap 3c ochrona huba, etap 6 SignalR w grupach per użytkownik/mailbox): Clients.All nie jest używane
    /// dla zdarzeń mailboxów.
    /// Stan po etapie 3c: luka ZAWĘŻONA, nie zamknięta. Hub wymaga zalogowania (anonimowe połączenie = 401,
    /// test E2ETests_WebAuth), ale każdy zalogowany nadal dostaje zdarzenia wszystkich mailboxów, więc test
    /// pozostaje charakteryzujący do etapu 6.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 6")]
    [Trait(SecurityGapTraits.GapRequirement, "28")]
    public class SignalRBroadcastsToAllClientsTests
    {
        private static (NotificationsHub hub, IClientProxy all) CreateHub()
        {
            var all = Substitute.For<IClientProxy>();
            var clients = Substitute.For<IHubCallerClients>();
            clients.All.Returns(all);
            var hub = new NotificationsHub { Clients = clients };
            return (hub, all);
        }

        [Fact]
        public async Task SecurityGap_OnMessagesChanged_BroadcastsMailboxNameToAllClients()
        {
            var (hub, all) = CreateHub();

            await hub.OnMessagesChanged("AliceBox");

            // OBECNIE: nazwa mailboxa alice trafia do wszystkich klientów.
            await all.Received(1).SendCoreAsync(
                "messageschanged",
                Arg.Is<object[]>(a => a.Length == 1 && (string)a[0] == "AliceBox"),
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task SecurityGap_OnFoldersChanged_BroadcastsMailboxNameToAllClients()
        {
            var (hub, all) = CreateHub();

            await hub.OnFoldersChanged("AliceBox");

            await all.Received(1).SendCoreAsync(
                "folderschanged",
                Arg.Is<object[]>(a => a.Length == 1 && (string)a[0] == "AliceBox"),
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task SecurityGap_OnSessionUpdated_BroadcastsToAllClients()
        {
            var (hub, all) = CreateHub();
            var sessionId = Guid.NewGuid();

            await hub.OnSessionUpdated(sessionId);

            await all.Received(1).SendCoreAsync(
                "sessionupdated",
                Arg.Is<object[]>(a => a.Length == 1 && (Guid)a[0] == sessionId),
                Arg.Any<CancellationToken>());
        }
    }
}
