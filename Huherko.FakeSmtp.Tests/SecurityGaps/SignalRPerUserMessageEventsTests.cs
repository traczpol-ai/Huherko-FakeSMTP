using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.SignalR;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 6 (ADR-023). Wcześniej (etap 2, test SignalRBroadcastsToAllClientsTests) NotificationsHub
    /// wysyłał <c>messageschanged</c>/<c>folderschanged</c> z nazwą mailboxa do Clients.All, więc każdy zalogowany
    /// dowiadywał się o ruchu w cudzych mailboxach. Teraz zdarzenie dostają tylko podłączeni użytkownicy, których
    /// zakres ACL obejmuje zmienioną wiadomość (Clients.Users), a hub nie ma metod wywoływalnych przez klienta.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 6")]
    [Trait(SecurityGapTraits.GapRequirement, "28")]
    public class SignalRPerUserMessageEventsTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private readonly ConnectedUsersRegistry registry = new ConnectedUsersRegistry();
        private readonly IHubClients clients = Substitute.For<IHubClients>();
        private readonly IClientProxy all = Substitute.For<IClientProxy>();
        private readonly List<(string Method, string[] Users, object[] Args)> sent = new();
        private readonly NotificationsSender sender;
        private readonly AppUser alice;
        private readonly AppUser bob;
        private readonly AppUser admin;

        public SignalRPerUserMessageEventsTests()
        {
            clients.All.Returns(all);
            clients.Users(Arg.Any<IReadOnlyList<string>>()).Returns(ci =>
            {
                var users = ci.Arg<IReadOnlyList<string>>().ToArray();
                var proxy = Substitute.For<IClientProxy>();
                proxy.SendCoreAsync(Arg.Any<string>(), Arg.Any<object[]>(), Arg.Any<CancellationToken>())
                    .Returns(c =>
                    {
                        sent.Add((c.ArgAt<string>(0), users, c.ArgAt<object[]>(1)));
                        return Task.CompletedTask;
                    });
                return proxy;
            });
            var hubContext = Substitute.For<IHubContext<NotificationsHub>>();
            hubContext.Clients.Returns(clients);
            sender = new NotificationsSender(hubContext, registry);
            world.Sender = sender;

            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
            registry.Add("c-alice", alice.Id);
            registry.Add("c-bob", bob.Id);
            registry.Add("c-admin", admin.Id);
        }

        public void Dispose() => world.Dispose();

        private string[] Recipients(string method) =>
            sent.Where(s => s.Method == method).SelectMany(s => s.Users).OrderBy(u => u).ToArray();

        private string[] Ids(params AppUser[] users) => users.Select(u => u.Id.ToString()).OrderBy(u => u).ToArray();

        [Fact]
        public async Task NewMessageForAlice_NotifiesOnlyAliceAndAdministrator_NeverAll()
        {
            Guid id = await world.AddMessage("for-alice", new[] { "alice@example.com" }, mailboxName: "AliceBox");

            await sender.NotifyMessagesChangedAsync(world.NewContext(), "AliceBox", new[] { id });

            Recipients("messageschanged").Should().Equal(Ids(alice, admin));
            sent.Single().Args.Should().Equal("AliceBox");
            await all.DidNotReceiveWithAnyArgs().SendCoreAsync(default, default, default);
        }

        [Fact]
        public async Task DisconnectedOrDisabledUsers_AreNotNotified()
        {
            Guid id = await world.AddMessage("for-alice", new[] { "alice@example.com" });
            registry.Remove("c-admin");
            world.SetEnabled(alice.Id, false);

            await sender.NotifyMessagesChangedAsync(world.NewContext(), "Default", new[] { id });

            sent.Should().BeEmpty();
        }

        [Fact]
        public async Task FoldersChanged_GoesOnlyToUsersWhoSeeTheMailbox()
        {
            await world.AddMessage("for-bob", new[] { "bob@example.com" }, mailboxName: "BobBox");

            await sender.NotifyFoldersChangedAsync(world.NewContext(), "BobBox");

            Recipients("folderschanged").Should().Equal(Ids(bob, admin));
            await all.DidNotReceiveWithAnyArgs().SendCoreAsync(default, default, default);
        }

        [Fact]
        public async Task RepositoryDelete_AudienceComputedBeforeDeletion()
        {
            Guid id = await world.AddMessage("for-bob", new[] { "bob@example.com" });
            var context = world.NewContext();
            var repository = new MessagesRepository(new ImmediateTaskQueue(), sender, context, new MessageAccessService(context));

            (await repository.DeleteMessageInScope(id, AccessPrincipal.Administrator(admin.Id))).Should().BeTrue();

            Recipients("messageschanged").Should().Equal(Ids(bob, admin));
        }

        [Fact]
        public async Task RepositoryMarkRead_NotifiesOnlyUsersWithMessageInScope()
        {
            Guid id = await world.AddMessage("for-alice", new[] { "alice@example.com" });
            var context = world.NewContext();
            var access = new MessageAccessService(context);
            var repository = new MessagesRepository(new ImmediateTaskQueue(), sender, context, access);

            (await repository.MarkMessageReadInScope(id, await access.GetPrincipalAsync(alice.Id))).Should().BeTrue();

            Recipients("messageschanged").Should().Equal(Ids(alice, admin));
        }

        [Fact]
        public async Task ServerAndMailboxListEvents_CarryNoData()
        {
            await sender.OnServerChanged();
            await sender.OnMailboxesChanged();
            await sender.OnAllMessagesChanged();

            await all.Received(1).SendCoreAsync("serverchanged", Arg.Is<object[]>(a => a.Length == 0), Arg.Any<CancellationToken>());
            await all.Received(1).SendCoreAsync("mailboxeschanged", Arg.Is<object[]>(a => a.Length == 0), Arg.Any<CancellationToken>());
            await all.Received(1).SendCoreAsync("messageschanged", Arg.Is<object[]>(a => a.Length == 1 && (string)a[0] == "*"), Arg.Any<CancellationToken>());
        }

        [Fact]
        public void Hub_HasNoClientInvokableMethods()
        {
            // SignalR wystawia klientom każdą publiczną metodę instancji huba. Upstream miał tam metody wysyłające,
            // więc dowolny zalogowany klient mógł rozesłać fałszywe zdarzenia (np. log serwera do administratorów).
            var methods = typeof(NotificationsHub)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && m.GetBaseDefinition().DeclaringType == typeof(NotificationsHub))
                .Select(m => m.Name)
                .ToArray();

            methods.Should().BeEmpty();
        }
    }
}
