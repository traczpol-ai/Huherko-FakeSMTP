using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Rnwood.SmtpServer;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (SA-004): limits on concurrent SMTP connections and recipients per message.</summary>
    public class SmtpLimitsTests
    {
        [Theory]
        [InlineData(0, 5000, false)]
        [InlineData(100, 99, false)]
        [InlineData(100, 100, true)]
        [InlineData(1, 1, true)]
        [InlineData(1, 0, false)]
        public void RecipientLimit_Boundaries(int max, int current, bool expected)
        {
            RecipientLimit.IsExceeded(max, current).Should().Be(expected);
        }

        [Fact]
        public void Defaults_AreTheRecommendedValues()
        {
            var options = new Huherko.FakeSmtp.Server.Settings.ServerOptions();
            options.MaxConnections.Should().Be(100);
            options.MaxRecipientsPerMessage.Should().Be(100);
            options.MaxConnectionsPerClient.Should().Be(25);
        }

        [Fact]
        public async Task ConnectionsFromOneClientAboveThePerClientLimit_AreRefusedWith421_WhileTheServerHasFreeSlots()
        {
            // R5-009 (RA-006): one client holding connections must not be able to use every slot.
            using var server = new Rnwood.SmtpServer.SmtpServer(ServerOptions_ForTest());
            server.MaxConnections = 50;
            server.MaxConnectionsPerClient = 2;
            server.Start();
            int port = server.ListeningEndpoints[0].Port;
            var clients = new System.Collections.Generic.List<TcpClient>();
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    var c = new TcpClient();
                    await c.ConnectAsync(IPAddress.Loopback, port);
                    clients.Add(c);
                    (await ReadLineAsync(c)).Should().StartWith("220");
                }

                var third = new TcpClient();
                clients.Add(third);
                await third.ConnectAsync(IPAddress.Loopback, port);
                (await ReadLineAsync(third)).Should().StartWith("421");
            }
            finally
            {
                foreach (var c in clients)
                {
                    c.Dispose();
                }

                server.Stop();
            }
        }

        private static async Task<string> ReadLineAsync(TcpClient client)
        {
            var buffer = new byte[256];
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            int n = await client.GetStream().ReadAsync(buffer, cts.Token);
            return Encoding.ASCII.GetString(buffer, 0, n);
        }

        [Fact]
        public async Task ConnectionsAboveTheLimit_AreRefusedWith421_AndFreedSlotsAreReused()
        {
            using var server = new Rnwood.SmtpServer.SmtpServer(ServerOptions_ForTest());
            server.MaxConnections = 2;
            server.Start();
            int port = server.ListeningEndpoints[0].Port;
            var clients = new System.Collections.Generic.List<TcpClient>();
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    var c = new TcpClient();
                    await c.ConnectAsync(IPAddress.Loopback, port);
                    clients.Add(c);
                    (await ReadLineAsync(c)).Should().StartWith("220");
                }

                var third = new TcpClient();
                clients.Add(third);
                await third.ConnectAsync(IPAddress.Loopback, port);
                (await ReadLineAsync(third)).Should().StartWith("421");

                clients[0].Close();
                string banner = "";
                for (int attempt = 0; attempt < 20 && !banner.StartsWith("220", StringComparison.Ordinal); attempt++)
                {
                    await Task.Delay(250);
                    using var again = new TcpClient();
                    await again.ConnectAsync(IPAddress.Loopback, port);
                    banner = await ReadLineAsync(again);
                }

                banner.Should().StartWith("220", "a closed connection frees its slot");
            }
            finally
            {
                foreach (var c in clients)
                {
                    c.Dispose();
                }

                server.Stop();
            }
        }

        private static IServerOptions ServerOptions_ForTest() =>
            Rnwood.SmtpServer.ServerOptions.Builder()
                .WithDomainName("test")
                .WithBindAddress(IPAddress.Loopback)
                .WithPort((int)StandardSmtpPort.AssignAutomatically)
                .Build();
    }
}
