using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Imap;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.Hubs;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Acl;
using Rnwood.Smtp4dev.Server.Identity;
using Rnwood.Smtp4dev.Server.Settings;

namespace Rnwood.Smtp4dev.Tests.TestHelpers
{
    /// <summary>
    /// Etap 8: prawdziwy serwer IMAP (LumiSoft + SessionHandler) w procesie testu na bazie <see cref="AclWorld"/>,
    /// z prawdziwymi usługami kont, ACL i powiadomień (hub SignalR podstawiony, wysłane zdarzenia w <see cref="Sent"/>).
    /// Klient: MailKit, jak w E2E.
    /// </summary>
    internal sealed class ImapAclHarness : IDisposable
    {
        private readonly ServiceProvider services;
        private readonly ImapServer server;
        private readonly List<ImapClient> clients = new();

        public ImapAclHarness(Action<ServerOptions> configure = null, TimeProvider timeProvider = null)
        {
            Options = new ServerOptions
            {
                ImapPort = GetFreePort(),
                AllowRemoteConnections = false,
                DisableIPv6 = true,
                HostName = "localhost",
            };
            configure?.Invoke(Options);

            var hubClients = Substitute.For<IHubClients>();
            hubClients.All.Returns(Substitute.For<IClientProxy>());
            hubClients.Users(Arg.Any<IReadOnlyList<string>>()).Returns(ci =>
            {
                var users = ci.Arg<IReadOnlyList<string>>().ToArray();
                var proxy = Substitute.For<IClientProxy>();
                proxy.SendCoreAsync(Arg.Any<string>(), Arg.Any<object[]>(), Arg.Any<CancellationToken>())
                    .Returns(c =>
                    {
                        Sent.Enqueue((c.ArgAt<string>(0), users, c.ArgAt<object[]>(1)));
                        return Task.CompletedTask;
                    });
                return proxy;
            });
            var hubContext = Substitute.For<IHubContext<NotificationsHub>>();
            hubContext.Clients.Returns(hubClients);
            Sender = new NotificationsSender(hubContext, Connected);
            World.Sender = Sender;

            var collection = new ServiceCollection();
            collection.AddScoped(_ => new Smtp4devDbContext(World.ContextOptions));
            collection.AddScoped<IMessageAccessService>(sp => new MessageAccessService(sp.GetRequiredService<Smtp4devDbContext>()));
            collection.AddScoped<IMessagesRepository>(sp => new MessagesRepository(new ImmediateTaskQueue(), Sender,
                sp.GetRequiredService<Smtp4devDbContext>(), sp.GetRequiredService<IMessageAccessService>()));
            collection.AddSingleton<INotificationsSender>(Sender);
            collection.AddSingleton<IAppPasswordHasher, AppPasswordHasher>();
            collection.AddSingleton<IPasswordPolicy, PasswordPolicy>();
            collection.AddScoped<IAccountService>(sp => new AccountService(sp.GetRequiredService<Smtp4devDbContext>(),
                sp.GetRequiredService<IAppPasswordHasher>(), sp.GetRequiredService<IPasswordPolicy>(), new LoginLockoutOptions(),
                timeProvider ?? TimeProvider.System));
            services = collection.BuildServiceProvider();

            server = new ImapServer(new TestOptionsMonitor<ServerOptions>(Options), null, services.GetRequiredService<IServiceScopeFactory>());
            server.TryStart();
            for (int i = 0; i < 100 && !server.IsRunning; i++)
            {
                Thread.Sleep(50);
            }

            if (!server.IsRunning)
            {
                throw new InvalidOperationException("IMAP server did not start");
            }
        }

        public AclWorld World { get; } = new AclWorld();

        public ServerOptions Options { get; }

        public ConnectedUsersRegistry Connected { get; } = new ConnectedUsersRegistry();

        public NotificationsSender Sender { get; }

        public ConcurrentQueue<(string Method, string[] Users, object[] Args)> Sent { get; } = new();

        public int Port => Options.ImapPort.Value;

        /// <summary>Usługi serwera (np. do wywołania handlera sesji bez sieci).</summary>
        public IServiceScopeFactory ScopeFactory => services.GetRequiredService<IServiceScopeFactory>();

        public ImapClient Connect()
        {
            var client = new ImapClient();
            clients.Add(client);
            client.Connect("127.0.0.1", Port, MailKit.Security.SecureSocketOptions.None);
            return client;
        }

        public ImapClient Login(string userName, string password)
        {
            var client = Connect();
            client.Authenticate(userName, password);
            return client;
        }

        /// <summary>
        /// Surowa sesja IMAP (bez logiki klienta, który sam odmawia np. STORE w folderze tylko do odczytu).
        /// Każda linia polecenia musi mieć znacznik; zwraca odpowiedzi serwera aż do linii ze znacznikiem.
        /// </summary>
        public RawImapSession Raw() => new RawImapSession(Port);

        public string[] Recipients(string method) =>
            Sent.Where(s => s.Method == method).SelectMany(s => s.Users).Distinct().OrderBy(u => u).ToArray();

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public void Dispose()
        {
            foreach (var client in clients)
            {
                try
                {
                    if (client.IsConnected) client.Disconnect(true);
                }
                catch
                {
                    // Serwer mógł już zamknąć połączenie.
                }

                client.Dispose();
            }

            server.Stop();
            services.Dispose();
            World.Dispose();
        }
    }

    internal sealed class RawImapSession : IDisposable
    {
        private readonly TcpClient tcp;
        private readonly System.IO.StreamReader reader;
        private readonly System.IO.StreamWriter writer;

        public RawImapSession(int port)
        {
            tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, port);
            tcp.ReceiveTimeout = 10000;
            var stream = tcp.GetStream();
            reader = new System.IO.StreamReader(stream, System.Text.Encoding.ASCII);
            writer = new System.IO.StreamWriter(stream, System.Text.Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            Greeting = reader.ReadLine();
        }

        public string Greeting { get; }

        /// <summary>Wysyła polecenie i zwraca odpowiedzi do linii ze znacznikiem (albo do kontynuacji „+”).</summary>
        public List<string> Send(string taggedCommand)
        {
            string tag = taggedCommand.Split(' ')[0];
            writer.WriteLine(taggedCommand);
            var lines = new List<string>();
            while (true)
            {
                string line = reader.ReadLine();
                if (line == null)
                {
                    return lines;
                }

                lines.Add(line);
                if (line.StartsWith(tag + " ", StringComparison.Ordinal) || line.StartsWith("+", StringComparison.Ordinal))
                {
                    return lines;
                }
            }
        }

        /// <summary>Linia ze znacznikiem (wynik polecenia).</summary>
        public string Command(string taggedCommand) => Send(taggedCommand).Last();

        public void Dispose() => tcp.Dispose();
    }
}
