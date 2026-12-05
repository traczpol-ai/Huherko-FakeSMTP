using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using NSubstitute;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Identity;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 4 (ADR-020): zdarzenia sesji SMTP i wpisy logu serwera idą tylko do grupy
    /// administratorów, a do grupy trafiają wyłącznie połączenia z rolą Administrator.
    /// Wcześniej (etap 2) `sessionupdated` szło do Clients.All.
    /// Etap 6 (ADR-023): wysyłka przeniesiona z huba do <see cref="NotificationsSender"/> (IHubContext).
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 4")]
    [Trait(SecurityGapTraits.GapRequirement, "28")]
    public class SignalRAdministrativeEventsTests
    {
        private static (NotificationsSender sender, IClientProxy all, IClientProxy admins) CreateSender()
        {
            var all = Substitute.For<IClientProxy>();
            var admins = Substitute.For<IClientProxy>();
            var clients = Substitute.For<IHubClients>();
            clients.All.Returns(all);
            clients.Group(NotificationsHub.AdministratorsGroup).Returns(admins);
            var hubContext = Substitute.For<IHubContext<NotificationsHub>>();
            hubContext.Clients.Returns(clients);
            return (new NotificationsSender(hubContext, new ConnectedUsersRegistry()), all, admins);
        }

        [Fact]
        public async Task SessionAndServerLogEvents_GoOnlyToAdministratorsGroup()
        {
            var (sender, all, admins) = CreateSender();
            var sessionId = Guid.NewGuid();

            await sender.OnSessionUpdated(sessionId);
            await sender.OnSessionsChanged();
            await sender.OnServerLogReceived(new Service.LogEntry());

            await admins.Received(1).SendCoreAsync("sessionupdated",
                Arg.Is<object[]>(a => a.Length == 1 && (Guid)a[0] == sessionId), Arg.Any<CancellationToken>());
            await admins.Received(1).SendCoreAsync("sessionschanged", Arg.Any<object[]>(), Arg.Any<CancellationToken>());
            await admins.Received(1).SendCoreAsync("serverlogreceived", Arg.Any<object[]>(), Arg.Any<CancellationToken>());
            await all.DidNotReceiveWithAnyArgs().SendCoreAsync(default, default, default);
        }

        [Theory]
        [InlineData(Role.AdministratorId, true)]
        [InlineData(Role.UserId, false)]
        public async Task OnConnected_AddsOnlyAdministratorsToGroup_AndRegistersEveryUser(int roleId, bool expected)
        {
            var registry = new ConnectedUsersRegistry();
            var hub = new NotificationsHub(registry);
            var groups = Substitute.For<IGroupManager>();
            var context = Substitute.For<HubCallerContext>();
            context.ConnectionId.Returns("conn-1");
            var user = new AppUser { UserName = "u", NormalizedUserName = "U", RoleId = roleId };
            context.User.Returns(AppAuth.CreatePrincipal(user));
            hub.Context = context;
            hub.Groups = groups;

            await hub.OnConnectedAsync();

            if (expected)
            {
                await groups.Received(1).AddToGroupAsync("conn-1", NotificationsHub.AdministratorsGroup, Arg.Any<CancellationToken>());
            }
            else
            {
                await groups.DidNotReceiveWithAnyArgs().AddToGroupAsync(default, default, default);
            }

            Assert.Equal(new[] { user.Id }, registry.GetConnectedUserIds());
            await hub.OnDisconnectedAsync(null);
            Assert.Empty(registry.GetConnectedUserIds());
        }
    }
}
