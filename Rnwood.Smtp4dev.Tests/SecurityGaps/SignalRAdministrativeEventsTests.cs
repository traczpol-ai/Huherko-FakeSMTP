using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using NSubstitute;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Hubs;
using Rnwood.Smtp4dev.Server.Identity;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 4 (ADR-020): zdarzenia sesji SMTP i wpisy logu serwera idą tylko do grupy
    /// administratorów, a do grupy trafiają wyłącznie połączenia z rolą Administrator.
    /// Wcześniej (etap 2) `sessionupdated` szło do Clients.All.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 4")]
    [Trait(SecurityGapTraits.GapRequirement, "28")]
    public class SignalRAdministrativeEventsTests
    {
        private static (NotificationsHub hub, IClientProxy all, IClientProxy admins) CreateHub()
        {
            var all = Substitute.For<IClientProxy>();
            var admins = Substitute.For<IClientProxy>();
            var clients = Substitute.For<IHubCallerClients>();
            clients.All.Returns(all);
            clients.Group(NotificationsHub.AdministratorsGroup).Returns(admins);
            return (new NotificationsHub { Clients = clients }, all, admins);
        }

        [Fact]
        public async Task SessionAndServerLogEvents_GoOnlyToAdministratorsGroup()
        {
            var (hub, all, admins) = CreateHub();
            var sessionId = Guid.NewGuid();

            await hub.OnSessionUpdated(sessionId);
            await hub.OnSessionsChanged();
            await hub.OnServerLogReceived(new Service.LogEntry());

            await admins.Received(1).SendCoreAsync("sessionupdated",
                Arg.Is<object[]>(a => a.Length == 1 && (Guid)a[0] == sessionId), Arg.Any<CancellationToken>());
            await admins.Received(1).SendCoreAsync("sessionschanged", Arg.Any<object[]>(), Arg.Any<CancellationToken>());
            await admins.Received(1).SendCoreAsync("serverlogreceived", Arg.Any<object[]>(), Arg.Any<CancellationToken>());
            await all.DidNotReceiveWithAnyArgs().SendCoreAsync(default, default, default);
        }

        [Theory]
        [InlineData(Role.AdministratorId, true)]
        [InlineData(Role.UserId, false)]
        public async Task OnConnected_AddsOnlyAdministratorsToGroup(int roleId, bool expected)
        {
            var hub = new NotificationsHub();
            var groups = Substitute.For<IGroupManager>();
            var context = Substitute.For<HubCallerContext>();
            context.ConnectionId.Returns("conn-1");
            context.User.Returns(AppAuth.CreatePrincipal(new AppUser { UserName = "u", NormalizedUserName = "U", RoleId = roleId }));
            var features = new FeatureCollection();
            features.Set(Substitute.For<IConnectionHeartbeatFeature>());
            context.Features.Returns(features);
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
        }
    }
}
