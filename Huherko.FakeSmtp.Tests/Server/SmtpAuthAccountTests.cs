using System;
using System.Linq;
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
using Huherko.FakeSmtp.Server.Diagnostics;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Retention;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.Server.Listeners;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server
{
    /// <summary>
    /// O3 (ADR-040): SMTP AUTH kontami z bazy na prawdziwym <see cref="FakeSmtpServer"/> (MailKit jako klient).
    /// Konto z bazy decyduje samo (PLAIN/LOGIN, blokada wspólna z Web), CRAM-MD5 tylko dla przestarzałej listy
    /// <c>ServerOptions.Users</c>, która działa wyłącznie dla loginów spoza bazy.
    /// </summary>
    public class SmtpAuthAccountTests : IDisposable
    {
        private const string Password = "Smtp-Haslo-Zielone-2026";
        private const string LegacyPassword = "legacy-plaintext-1";
        private readonly AclWorld world = new();
        private readonly ServiceProvider services;
        private readonly FakeSmtpServer server;
        private readonly int port = ListenerTestPorts.Free();
        private readonly ServerOptions options;

        public SmtpAuthAccountTests()
        {
            options = new ServerOptions
            {
                Port = port,
                ImapPort = null,
                Pop3Port = null,
                AllowRemoteConnections = false,
                DisableIPv6 = true,
                HostName = "localhost",
                TlsMode = TlsMode.None,
                AuthenticationRequired = true,
                Users = new[]
                {
                    new UserOptions { Username = "legacy", Password = LegacyPassword },
                    new UserOptions { Username = "alice", Password = LegacyPassword },
                },
            };
            var serverMonitor = new TestOptionsMonitor<ServerOptions>(options);
            var relayMonitor = new TestOptionsMonitor<RelayOptions>(new RelayOptions());

            var collection = new ServiceCollection();
            collection.AddScoped(_ => new FakeSmtpDbContext(world.ContextOptions));
            collection.AddScoped<MimeProcessingService>();
            collection.AddScoped<IAccountService>(sp => new AccountService(sp.GetRequiredService<FakeSmtpDbContext>(),
                new AppPasswordHasher(), new PasswordPolicy()));
            services = collection.BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();

            var addresses = new LocalAddressProvider();
            var manager = new ListenerManager(new EfListenerStore(scopes), serverMonitor, new ListenerValidator(addresses), addresses);
            var notifications = Substitute.For<INotificationsSender>();
            notifications.OnServerChanged().Returns(Task.CompletedTask);
            server = new FakeSmtpServer(scopes, serverMonitor, relayMonitor, notifications, _ => null, new ImmediateTaskQueue(),
                new ScriptingHost(relayMonitor, serverMonitor), manager);

            var alice = world.CreateUser("alice");
            world.SetPassword(alice.Id, Password);
            server.TryStart();
        }

        public void Dispose()
        {
            server.Stop();
            services.Dispose();
            world.Dispose();
        }

        private void Send(string user, string password, string mechanism = "PLAIN")
        {
            using var smtp = new SmtpClient();
            smtp.Connect("127.0.0.1", port, SecureSocketOptions.None, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            var credentials = new System.Net.NetworkCredential(user, password);
            SaslMechanism sasl = mechanism switch
            {
                "LOGIN" => new SaslMechanismLogin(credentials),
                "CRAM-MD5" => new SaslMechanismCramMd5(credentials),
                _ => new SaslMechanismPlain(credentials),
            };
            smtp.Authenticate(sasl);
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse("someone@example.com"));
            message.Subject = "auth " + user;
            message.Body = new TextPart("plain") { Text = "x" };
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
        }

        private async Task<Message> WaitForMessage()
        {
            for (int i = 0; i < 100; i++)
            {
                using var db = new FakeSmtpDbContext(world.ContextOptions);
                var message = await db.Messages.AsNoTracking().FirstOrDefaultAsync();
                if (message != null)
                {
                    return message;
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("message did not arrive");
        }

        [Theory]
        [InlineData("PLAIN")]
        [InlineData("LOGIN")]
        public async Task DatabaseAccount_AuthenticatesWithPlainOrLogin(string mechanism)
        {
            Send("alice", Password, mechanism);
            (await WaitForMessage()).AuthenticatedUser.Should().Be("alice");
        }

        [Fact]
        public void DatabaseAccount_DecidesAlone_LegacyPasswordForSameLoginIsRefused()
        {
            Action legacy = () => Send("alice", LegacyPassword, "PLAIN");
            legacy.Should().Throw<AuthenticationException>();
            world.NewContext().AppUsers.Single(u => u.UserName == "alice").FailedLoginCount.Should().Be(1,
                "nieudane SMTP AUTH liczy się do wspólnej blokady konta");
        }

        [Fact]
        public void DatabaseAccount_CramMd5IsRefused_BecauseItNeedsPlaintextPassword()
        {
            Action cram = () => Send("alice", Password, "CRAM-MD5");
            cram.Should().Throw<AuthenticationException>();
        }

        [Fact]
        public void DisabledOrPasswordChangePendingAccount_IsRefused()
        {
            var alice = world.NewContext().AppUsers.Single(u => u.UserName == "alice");
            world.UpdateUser(alice.Id, u => u.MustChangePassword = true);
            Action pending = () => Send("alice", Password, "PLAIN");
            pending.Should().Throw<AuthenticationException>();

            world.UpdateUser(alice.Id, u => { u.MustChangePassword = false; u.IsEnabled = false; });
            Action disabled = () => Send("alice", Password, "PLAIN");
            disabled.Should().Throw<AuthenticationException>();
        }

        [Theory]
        [InlineData("PLAIN")]
        [InlineData("CRAM-MD5")]
        public async Task LegacyConfigUser_OutsideDatabase_StillWorks(string mechanism)
        {
            Send("legacy", LegacyPassword, mechanism);
            (await WaitForMessage()).AuthenticatedUser.Should().Be("legacy");
        }

        [Fact]
        public async Task Diagnostics_WarnAboutPlaintextLegacyPasswords()
        {
            using var context = world.NewContext();
            var report = await new DiagnosticsService(context, new TestOptionsMonitor<ServerOptions>(options),
                new TestOptionsMonitor<RelayOptions>(new RelayOptions()), new RetentionStatus(), world.AuditLogFor()).GetReportAsync();
            report.Warnings.Should().Contain(w => w.Contains("2 legacy SMTP AUTH user(s)"));
            report.Warnings.Should().NotContain(w => w.Contains(LegacyPassword));
        }
    }
}
