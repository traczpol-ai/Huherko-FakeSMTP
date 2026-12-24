using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>
    /// Etap 11a (GAP wym. 1, ADR-030) na prawdziwym <see cref="FakeSmtpServer"/> z bazą SQLite: dwa porty SMTP
    /// przyjmują pocztę, wiadomość zapamiętuje port i adres listenera (reguła <c>SMTP_LISTENER</c>), listener z bazy
    /// startuje razem z serwerem, zatrzymanie serwera zamyka wszystkie porty.
    /// </summary>
    public class SmtpListenerIntegrationTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly ServiceProvider services;
        private readonly FakeSmtpServer server;
        private readonly ListenerManager manager;
        private readonly int defaultPort = ListenerTestPorts.Free();

        public SmtpListenerIntegrationTests()
        {
            var options = new ServerOptions
            {
                Port = defaultPort,
                ImapPort = null,
                Pop3Port = null,
                AllowRemoteConnections = false,
                DisableIPv6 = true,
                HostName = "localhost",
                TlsMode = TlsMode.None,
                // ADR-098: a broken certificate for the encrypted IMAP/POP3 listeners must not stop SMTP without TLS.
                TlsCertificate = "missing-certificate.pfx",
            };
            var serverMonitor = new TestOptionsMonitor<ServerOptions>(options);
            var relayMonitor = new TestOptionsMonitor<RelayOptions>(new RelayOptions());

            var collection = new ServiceCollection();
            collection.AddScoped(_ => new FakeSmtpDbContext(world.ContextOptions));
            collection.AddScoped<MimeProcessingService>();
            services = collection.BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();

            var addresses = new LocalAddressProvider();
            manager = new ListenerManager(new EfListenerStore(scopes), serverMonitor, new ListenerValidator(addresses), addresses);
            var notifications = Substitute.For<INotificationsSender>();
            notifications.OnServerChanged().Returns(Task.CompletedTask);
            server = new FakeSmtpServer(scopes, serverMonitor, relayMonitor, notifications, _ => null, new ImmediateTaskQueue(),
                new ScriptingHost(relayMonitor, serverMonitor), manager);
        }

        public void Dispose()
        {
            server.Stop();
            services.Dispose();
            world.Dispose();
        }

        private static void Send(int port, string subject)
        {
            using var smtp = new SmtpClient();
            smtp.Connect("127.0.0.1", port, SecureSocketOptions.None, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse("someone@example.com"));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = subject };
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
        }

        private async Task<Message[]> WaitForMessages(int count)
        {
            for (int i = 0; i < 100; i++)
            {
                using var db = new FakeSmtpDbContext(world.ContextOptions);
                var messages = await db.Messages.AsNoTracking().OrderBy(m => m.Subject).ToArrayAsync();
                if (messages.Length >= count)
                {
                    return messages;
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("messages did not arrive");
        }

        [Fact]
        public async Task TwoSmtpPorts_ReceiveMail_AndMessagesRecordTheirListener()
        {
            server.TryStart();
            server.Exception.Should().BeNull();
            int secondPort = ListenerTestPorts.Free();

            var created = await manager.CreateAsync(new ListenerInput { Name = "Partner", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = secondPort });
            created.Succeeded.Should().BeTrue(created.Message);
            server.ListeningEndpoints.Select(e => e.Port).Should().Equal(defaultPort, secondPort);

            Send(defaultPort, "a-default");
            Send(secondPort, "b-partner");
            var messages = await WaitForMessages(2);

            messages[0].LocalPort.Should().Be(defaultPort);
            messages[1].LocalPort.Should().Be(secondPort);
            messages[1].LocalAddress.Should().Be("127.0.0.1");

            // Reguła SMTP_LISTENER na drugim porcie widzi tylko wiadomość z tego listenera.
            var user = world.CreateUser("partner-user", rules: (AccessRuleType.SMTP_LISTENER, $"127.0.0.1:{secondPort}"));
            using var db = world.NewContext();
            var access = new MessageAccessService(db);
            var principal = await access.GetPrincipalAsync(user.Id);
            var visible = await access.ApplyScope(db.Messages.AsNoTracking(), principal).Select(m => m.Subject).ToArrayAsync();
            visible.Should().Equal("b-partner");
        }

        [Fact]
        public async Task SavedListener_StartsWithServer_AndStopClosesAllPorts()
        {
            int secondPort = ListenerTestPorts.Free();
            using (var db = world.NewContext())
            {
                db.Listeners.Add(new Listener { Id = Guid.NewGuid(), Name = "Saved", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = secondPort });
                db.Listeners.Add(new Listener { Id = Guid.NewGuid(), Name = "Off", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = ListenerTestPorts.Free(), Enabled = false });
                await db.SaveChangesAsync();
            }

            server.TryStart();
            server.IsRunning.Should().BeTrue();
            ListenerTestPorts.Accepts(secondPort).Should().BeTrue();
            var states = (await manager.GetStatesAsync()).ToDictionary(s => s.Name);
            states["Saved"].Status.Should().Be("Running");
            states["Off"].Status.Should().Be("Disabled");

            Send(secondPort, "via-saved");
            (await WaitForMessages(1)).Single().LocalPort.Should().Be(secondPort);

            server.Stop();
            server.IsRunning.Should().BeFalse();
            ListenerTestPorts.Accepts(secondPort).Should().BeFalse();
            ListenerTestPorts.Accepts(defaultPort).Should().BeFalse();
            (await manager.GetStatesAsync()).Single(s => s.Name == "Saved").Status.Should().Be("Stopped");
        }

        [Fact]
        public async Task DefaultListenerFailure_IsReportedAsServerException_ButSavedListenersStillStart()
        {
            int secondPort = ListenerTestPorts.Free();
            using (var db = world.NewContext())
            {
                db.Listeners.Add(new Listener { Id = Guid.NewGuid(), Name = "Saved", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = secondPort });
                await db.SaveChangesAsync();
            }

            using var occupied = new System.Net.Sockets.TcpListener(IPAddress.Loopback, defaultPort);
            occupied.Start();
            try
            {
                server.TryStart();
                server.Exception.Should().NotBeNull("upstream pokazuje błąd startu listenera domyślnego");
                ListenerTestPorts.Accepts(secondPort).Should().BeTrue();
                (await manager.GetStateAsync(DefaultListeners.SmtpId)).Status.Should().Be("Failed");
            }
            finally
            {
                occupied.Stop();
            }
        }
    }
}
