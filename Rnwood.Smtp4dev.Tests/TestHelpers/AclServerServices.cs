using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.Hubs;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Acl;
using Rnwood.Smtp4dev.Server.Identity;

namespace Rnwood.Smtp4dev.Tests.TestHelpers
{
    /// <summary>
    /// Usługi serwera IMAP/POP3 w procesie testu (etap 8, wydzielone w etapie 9): baza z <see cref="AclWorld"/>, prawdziwe
    /// konta, ACL, repozytorium i powiadomienia (hub SignalR podstawiony, wysłane zdarzenia w <paramref name="sent"/>).
    /// </summary>
    internal static class AclServerServices
    {
        public static ServiceProvider Build(AclWorld world, ConcurrentQueue<(string Method, string[] Users, object[] Args)> sent,
            ConnectedUsersRegistry connected, TimeProvider timeProvider, out NotificationsSender sender)
        {
            var hubClients = Substitute.For<IHubClients>();
            hubClients.All.Returns(Substitute.For<IClientProxy>());
            hubClients.Users(Arg.Any<IReadOnlyList<string>>()).Returns(ci =>
            {
                var users = ci.Arg<IReadOnlyList<string>>().ToArray();
                var proxy = Substitute.For<IClientProxy>();
                proxy.SendCoreAsync(Arg.Any<string>(), Arg.Any<object[]>(), Arg.Any<CancellationToken>())
                    .Returns(c =>
                    {
                        sent.Enqueue((c.ArgAt<string>(0), users, c.ArgAt<object[]>(1)));
                        return Task.CompletedTask;
                    });
                return proxy;
            });
            var hubContext = Substitute.For<IHubContext<NotificationsHub>>();
            hubContext.Clients.Returns(hubClients);
            sender = new NotificationsSender(hubContext, connected);
            world.Sender = sender;
            var notifications = sender;

            var collection = new ServiceCollection();
            collection.AddScoped(_ => new Smtp4devDbContext(world.ContextOptions));
            collection.AddScoped<IMessageAccessService>(sp => new MessageAccessService(sp.GetRequiredService<Smtp4devDbContext>()));
            collection.AddScoped<IMessagesRepository>(sp => new MessagesRepository(new ImmediateTaskQueue(), notifications,
                sp.GetRequiredService<Smtp4devDbContext>(), sp.GetRequiredService<IMessageAccessService>()));
            collection.AddSingleton<INotificationsSender>(notifications);
            collection.AddSingleton<IAppPasswordHasher, AppPasswordHasher>();
            collection.AddSingleton<IPasswordPolicy, PasswordPolicy>();
            // Etap 14: prawdziwy audit log w bazie świata testu (IMAP/POP3 zapisują logowania i usunięcia).
            var audit = new Rnwood.Smtp4dev.Server.Audit.AuditLog(world.ContextOptions, null, timeProvider);
            collection.AddSingleton<Rnwood.Smtp4dev.Server.Audit.IAuditLog>(audit);
            collection.AddScoped<IAccountService>(sp => new AccountService(sp.GetRequiredService<Smtp4devDbContext>(),
                sp.GetRequiredService<IAppPasswordHasher>(), sp.GetRequiredService<IPasswordPolicy>(), new LoginLockoutOptions(),
                timeProvider ?? TimeProvider.System, null, audit));
            return collection.BuildServiceProvider();
        }
    }
}
