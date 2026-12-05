using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MailKit.Net.Pop3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Pop3;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Tests.TestHelpers
{
    /// <summary>
    /// Etap 9: prawdziwy serwer POP3 Huherko FakeSMTP w procesie testu na bazie <see cref="AclWorld"/>, z prawdziwymi usługami
    /// kont, ACL i powiadomień (<see cref="AclServerServices"/>). Klient: MailKit (jak w E2E) albo surowa sesja.
    /// </summary>
    internal sealed class Pop3AclHarness : IDisposable
    {
        private readonly ServiceProvider services;
        private readonly Huherko.FakeSmtp.Server.Pop3.Pop3Server server;
        private readonly List<Pop3Client> clients = new();

        public Pop3AclHarness(Action<ServerOptions> configure = null, TimeProvider timeProvider = null, AclWorld sharedWorld = null)
        {
            // Etap 15: wspólny świat z innym harnessem (macierz ACL przez wszystkie kanały); wtedy świat nie jest zwalniany tutaj.
            ownsWorld = sharedWorld == null;
            World = sharedWorld ?? new AclWorld();
            Options = new ServerOptions
            {
                Pop3Port = 0,
                AllowRemoteConnections = false,
                DisableIPv6 = true,
                HostName = "localhost",
                Pop3TlsMode = TlsMode.None,
            };
            configure?.Invoke(Options);

            services = AclServerServices.Build(World, Sent, Connected, timeProvider, out var sender);
            Sender = sender;

            var monitor = new TestOptionsMonitor<ServerOptions>(Options);
            var addresses = new Huherko.FakeSmtp.Server.Listeners.LocalAddressProvider();
            Listeners = new Huherko.FakeSmtp.Server.Listeners.ListenerManager(
                new Huherko.FakeSmtp.Server.Listeners.EfListenerStore(services.GetRequiredService<IServiceScopeFactory>()), monitor,
                new Huherko.FakeSmtp.Server.Listeners.ListenerValidator(addresses), addresses);
            server = new Huherko.FakeSmtp.Server.Pop3.Pop3Server(monitor, NullLogger<Huherko.FakeSmtp.Server.Pop3.Pop3Server>.Instance,
                services.GetRequiredService<IServiceScopeFactory>(), Listeners);
            server.TryStart();
            for (int i = 0; i < 100 && !server.IsRunning; i++)
            {
                Thread.Sleep(50);
            }

            if (!server.IsRunning)
            {
                throw new InvalidOperationException("POP3 server did not start");
            }

            Port = server.ListeningPorts.First();
        }

        private readonly bool ownsWorld;

        public AclWorld World { get; }

        /// <summary>Menedżer listenerów serwera (etap 11b): dodatkowe instancje na innych portach.</summary>
        public Huherko.FakeSmtp.Server.Listeners.ListenerManager Listeners { get; }


        public ServerOptions Options { get; }

        public ConnectedUsersRegistry Connected { get; } = new ConnectedUsersRegistry();

        public NotificationsSender Sender { get; }

        public ConcurrentQueue<(string Method, string[] Users, object[] Args)> Sent { get; } = new();

        public int Port { get; }

        public Pop3Client Connect()
        {
            var client = new Pop3Client();
            clients.Add(client);
            client.Connect("127.0.0.1", Port, MailKit.Security.SecureSocketOptions.None);
            return client;
        }

        public Pop3Client Login(string userName, string password)
        {
            var client = Connect();
            client.Authenticate(userName, password);
            return client;
        }

        /// <summary>Surowa sesja POP3 (bez logiki klienta): odpowiedzi serwera dokładnie tak, jak je wysłał.</summary>
        public RawPop3Session Raw() => new RawPop3Session(Port);

        public string[] Recipients(string method) =>
            Sent.Where(s => s.Method == method).SelectMany(s => s.Users).Distinct().OrderBy(u => u).ToArray();

        public void Dispose()
        {
            foreach (var client in clients)
            {
                try
                {
                    if (client.IsConnected) client.Disconnect(false);
                }
                catch
                {
                    // Serwer mógł już zamknąć połączenie.
                }

                client.Dispose();
            }

            server.Stop();
            server.Dispose();
            services.Dispose();
            if (ownsWorld)
            {
                World.Dispose();
            }
        }
    }

    internal sealed class RawPop3Session : IDisposable
    {
        private readonly TcpClient tcp;
        private readonly System.IO.StreamReader reader;
        private readonly System.IO.StreamWriter writer;

        public RawPop3Session(int port)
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

        /// <summary>Polecenie z odpowiedzią jednoliniową.</summary>
        public string Command(string command)
        {
            writer.WriteLine(command);
            return reader.ReadLine();
        }

        /// <summary>
        /// Polecenie z odpowiedzią wieloliniową: linia statusu i (przy +OK) linie do kropki, bez cofania dot-stuffingu.
        /// </summary>
        public (string Status, List<string> Lines) MultiLine(string command)
        {
            writer.WriteLine(command);
            string status = reader.ReadLine();
            var lines = new List<string>();
            if (status == null || !status.StartsWith("+OK", StringComparison.Ordinal))
            {
                return (status, lines);
            }

            string line;
            while ((line = reader.ReadLine()) != null && line != ".")
            {
                lines.Add(line);
            }

            return (status, lines);
        }

        public bool Login(string userName, string password)
        {
            if (!Command("USER " + userName).StartsWith("+OK", StringComparison.Ordinal)) return false;
            return Command("PASS " + password).StartsWith("+OK", StringComparison.Ordinal);
        }

        /// <summary>Czy serwer zamknął połączenie (odczyt zwraca koniec strumienia).</summary>
        public bool IsClosedByServer()
        {
            try
            {
                return reader.ReadLine() == null;
            }
            catch (System.IO.IOException)
            {
                return true;
            }
        }

        public void Dispose() => tcp.Dispose();
    }
}
