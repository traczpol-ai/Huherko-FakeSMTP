using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using PopServer = Huherko.FakeSmtp.Server.Pop3.Pop3Server;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11 (S11-005, S11-008): POP3 clients that are silent, slow or send empty lines.</summary>
    public class Pop3ResilienceTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        private static PopServer Start(TlsMode mode, TimeSpan? handshake = null)
        {
            var services = new ServiceCollection();
            services.AddScoped<IMessagesRepository>(_ => new TestMessagesRepository());
            var provider = services.BuildServiceProvider();
            var server = new PopServer(new TestOptionsMonitor<ServerOptions>(new ServerOptions { Pop3Port = 0, Pop3TlsMode = mode, HostName = "localhost" }),
                NullLogger<PopServer>.Instance, provider.GetRequiredService<IServiceScopeFactory>(), provider);
            server.TlsHandshakeTimeout = handshake ?? server.TlsHandshakeTimeout;
            server.TryStart();
            return server;
        }

        private static async Task<TcpClient> Connect(PopServer server)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.ListeningPorts.First());
            return client;
        }

        [Theory]
        [InlineData("\r\n")]
        [InlineData("   \r\n")]
        public async Task EmptyCommand_GetsAnError_AndTheSessionGoesOn(string line)
        {
            using PopServer server = Start(TlsMode.None);
            using TcpClient client = await Connect(server);
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            (await reader.ReadLineAsync().WaitAsync(Limit)).Should().StartWith("+OK");

            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(line + "QUIT\r\n"));

            (await reader.ReadLineAsync().WaitAsync(Limit)).Should().StartWith("-ERR");
            (await reader.ReadLineAsync().WaitAsync(Limit)).Should().StartWith("+OK");
        }

        [Fact]
        public async Task SilentClient_DuringImplicitTlsHandshake_IsDisconnected()
        {
            using PopServer server = Start(TlsMode.ImplicitTls, TimeSpan.FromSeconds(1));
            using TcpClient client = await Connect(server);

            (await client.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(Limit)).Should().Be(0);
        }

        [Fact]
        public async Task SilentClient_AfterStls_IsDisconnected_WithoutAPlaintextLine()
        {
            using PopServer server = Start(TlsMode.StartTls, TimeSpan.FromSeconds(1));
            using TcpClient client = await Connect(server);
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            await reader.ReadLineAsync().WaitAsync(Limit);
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("STLS\r\n"));
            (await reader.ReadLineAsync().WaitAsync(Limit)).Should().StartWith("+OK");

            (await reader.ReadToEndAsync().WaitAsync(Limit)).Should().BeEmpty();
        }

        private sealed class CountingStream : MemoryStream
        {
            public int Writes { get; private set; }

            public override void Write(byte[] buffer, int offset, int count)
            {
                Writes++;
                base.Write(buffer, offset, count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                Writes++;
                base.Write(buffer);
            }

            public override void WriteByte(byte value)
            {
                Writes++;
                base.WriteByte(value);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Writes++;
                base.Write(buffer.Span);
                return ValueTask.CompletedTask;
            }
        }

        [Fact]
        public async Task Message_IsWrittenInChunks_NotByteByByte()
        {
            using var stream = new CountingStream();
            await Pop3ProtocolHelper.WriteDotStuffedMessageAsync(stream, new byte[1024 * 1024]);

            stream.Writes.Should().BeLessThan(100);
        }

        /// <summary>Boundary: dots and line ends around the chunk size give the same bytes as the plain definition of RFC 1939.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(Pop3ProtocolHelper.ChunkSize - 2)]
        [InlineData(Pop3ProtocolHelper.ChunkSize - 1)]
        [InlineData(Pop3ProtocolHelper.ChunkSize)]
        [InlineData(Pop3ProtocolHelper.ChunkSize + 1)]
        [InlineData(3 * Pop3ProtocolHelper.ChunkSize)]
        public async Task ChunkBoundaries_KeepDotStuffingAndTheEndMarker(int size)
        {
            foreach (string pattern in new[] { ".", ".\r\n", "a\n.", "ab\r\n..", "xyz" })
            {
                string text = string.Concat(Enumerable.Repeat(pattern, size / pattern.Length + 1))[..size];
                using var stream = new MemoryStream();

                await Pop3ProtocolHelper.WriteDotStuffedMessageAsync(stream, Encoding.ASCII.GetBytes(text));

                string expected = (text.StartsWith('.') ? "." : "") + text.Replace("\n.", "\n..") + (text.EndsWith("\r\n") ? "" : "\r\n") + ".\r\n";
                (Encoding.ASCII.GetString(stream.ToArray()) == expected).Should().BeTrue($"pattern '{pattern}' and size {size}");
            }
        }
    }
}
