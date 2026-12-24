using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Server.Pop3;
using Huherko.FakeSmtp.Server.Pop3.CommandHandlers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Data;
using System.Linq;
using Xunit;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Tests.Server.Pop3
{
    /// <summary>
    /// Testy handlerów POP3 bez sieci. Od etapu 9 (ADR-026) handlery w stanie TRANSACTION liczą widok z bazy, więc kontekst
    /// ma prawdziwe usługi (<see cref="AclServerServices"/>) i sesję zalogowaną kontem administratora z bazy.
    /// </summary>
    public class CommandHandlersTests : IDisposable
    {
        private const string AdminPassword = "Pop3-Handlery-Haslo-2026";

        private readonly AclWorld world = new AclWorld();
        private readonly ServiceProvider services;

        public CommandHandlersTests()
        {
            services = AclServerServices.Build(world, new System.Collections.Concurrent.ConcurrentQueue<(string, string[], object[])>(),
                new Huherko.FakeSmtp.Hubs.ConnectedUsersRegistry(), null, out _);
            var admin = world.CreateUser("admin", Role.AdministratorId);
            world.SetPassword(admin.Id, AdminPassword);
        }

        public void Dispose()
        {
            services.Dispose();
            world.Dispose();
        }

        private (Pop3SessionContext ctx, MemoryStream ms) CreateContext(ServerOptions options = null)
        {
            var ms = new MemoryStream();
            var writer = new StreamWriter(ms, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            var reader = new StreamReader(ms, Encoding.ASCII);
            options ??= new ServerOptions { Pop3TlsMode = TlsMode.None };
            var loggerFactory = LoggerFactory.Create(b => { });

            var ctx = new Pop3SessionContext
            {
                Stream = ms,
                Writer = writer,
                Reader = reader,
                Logger = loggerFactory.CreateLogger<Pop3SessionContext>(),
                Options = options,
                CancellationToken = CancellationToken.None,
                ScopeFactory = services.GetRequiredService<IServiceScopeFactory>(),
            };

            return (ctx, ms);
        }

        /// <summary>Kontekst po USER/PASS kontem administratora (maildrop = INBOX mailboxa Default).</summary>
        private async Task<(Pop3SessionContext ctx, MemoryStream ms)> CreateAuthenticatedContext(ServerOptions options = null)
        {
            var (ctx, ms) = CreateContext(options);
            ctx.IsSecure = true; // as after STLS: a password without TLS is refused (ADR-098)
            await new UserCommand().ExecuteAsync(ctx, "admin", CancellationToken.None);
            await new PassCommand().ExecuteAsync(ctx, AdminPassword, CancellationToken.None);
            Assert.True(ctx.Authenticated, ReadOutput(ms));
            ms.SetLength(0);
            return (ctx, ms);
        }

        /// <summary>Wiadomość w mailboxie Default z dokładnie podanymi bajtami.</summary>
        private async Task<Guid> AddRawMessage(byte[] data)
        {
            var id = await world.AddMessage("raw", new[] { "to@example.com" });
            using var db = world.NewContext();
            db.Messages.Single(m => m.Id == id).Data = data;
            db.SaveChanges();
            return id;
        }

        private string ReadOutput(MemoryStream ms)
        {
            // Return output currently in stream as ASCII string
            var bytes = ms.ToArray();
            return Encoding.ASCII.GetString(bytes);
        }

        [Fact]
        public async Task UserCommand_Accepts_Username()
        {
            var (ctx, ms) = CreateContext();
            var handler = new UserCommand();

            await handler.ExecuteAsync(ctx, "alice", CancellationToken.None);

            var outStr = ReadOutput(ms);
            Assert.StartsWith("+OK", outStr);
            Assert.Equal("alice", ctx.Username);
        }

        [Fact]
        public async Task PassCommand_Requires_User_And_Password_Then_Authenticates()
        {
            var (ctx, ms) = CreateContext();
            var handler = new PassCommand();

            // Without username
            await handler.ExecuteAsync(ctx, "pass", CancellationToken.None);
            Assert.StartsWith("-ERR", ReadOutput(ms));

            // Clear stream
            ms.SetLength(0);

            // Etap 9: wrong password for an existing account
            ctx.Username = "admin";
            await handler.ExecuteAsync(ctx, "secret", CancellationToken.None);
            Assert.StartsWith("-ERR", ReadOutput(ms));
            Assert.False(ctx.Authenticated);

            ms.SetLength(0);
            ctx.Username = "admin";
            await handler.ExecuteAsync(ctx, AdminPassword, CancellationToken.None);
            var outStr = ReadOutput(ms);
            Assert.Contains("+OK", outStr);
            Assert.True(ctx.Authenticated);
        }

        [Fact]
        public async Task StatCommand_Requires_Auth_And_Shows_Count_And_Size()
        {
            await AddRawMessage(Encoding.ASCII.GetBytes("Hello\r\n"));

            var (anonymous, anonymousMs) = CreateContext();
            var handler = new StatCommand();

            // Not authenticated
            await handler.ExecuteAsync(anonymous, null, CancellationToken.None);
            Assert.StartsWith("-ERR", ReadOutput(anonymousMs));

            var (ctx, ms) = await CreateAuthenticatedContext();
            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            var outStr = ReadOutput(ms);
            Assert.Equal("+OK 1 7\r\n", outStr);
        }

        [Fact]
        public async Task Retr_Writes_BinarySafe_And_DotStuffed()
        {
            var data = Encoding.ASCII.GetBytes("Hello\r\n." + "startsDot\r\nBinary\0\r\n");
            await AddRawMessage(data);

            var (ctx, ms) = await CreateAuthenticatedContext();
            var handler = new RetrCommand();

            await handler.ExecuteAsync(ctx, "1", CancellationToken.None);
            await ctx.Writer.FlushAsync();

            var all = ms.ToArray();
            // Find first CRLF (end of +OK header)
            var headerEnd = Array.IndexOf(all, (byte)0x0A); // LF index (we will adjust)
            // Better search for header CRLF (\r\n)
            int headerCr = -1;
            for (int i = 0; i + 1 < all.Length; i++)
            {
                if (all[i] == 0x0D && all[i + 1] == 0x0A) { headerCr = i; break; }
            }
            Assert.True(headerCr >= 0, "Header CRLF not found");
            int bodyStart = headerCr + 2;

            // Find terminator sequence \r\n.\r\n
            byte[] term = new byte[] { 0x0D, 0x0A, 0x2E, 0x0D, 0x0A };
            int termIndex = -1;
            for (int i = bodyStart; i + term.Length <= all.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < term.Length; j++)
                {
                    if (all[i + j] != term[j]) { match = false; break; }
                }
                if (match) { termIndex = i; break; }
            }

            Assert.True(termIndex > bodyStart, "Terminator not found");

            var bodyBytes = new ArraySegment<byte>(all, bodyStart, termIndex - bodyStart).ToArray();

            // Undo dot-stuffing
            var unstuffed = new MemoryStream();
            int p = 0;
            // If body starts with ".." then reduce to "."
            if (bodyBytes.Length >= 2 && bodyBytes[0] == (byte)'.' && bodyBytes[1] == (byte)'.')
            {
                unstuffed.WriteByte((byte)'.');
                p = 2;
            }
            while (p < bodyBytes.Length)
            {
                // Look for CRLF followed by ".."
                if (p + 3 <= bodyBytes.Length && bodyBytes[p] == 0x0D && bodyBytes[p + 1] == 0x0A && bodyBytes[p + 2] == (byte)'.' && p + 3 < bodyBytes.Length && bodyBytes[p + 3] == (byte)'.')
                {
                    // copy CRLF and single dot
                    unstuffed.WriteByte(0x0D);
                    unstuffed.WriteByte(0x0A);
                    unstuffed.WriteByte((byte)'.');
                    p += 4;
                    continue;
                }

                unstuffed.WriteByte(bodyBytes[p]);
                p++;
            }

            var result = unstuffed.ToArray();
            if (!result.SequenceEqual(data))
            {
                // Allow server to omit a final CRLF in the stored message when returning it — accept match without a trailing CRLF
                if (data.Length >= 2 && data[data.Length - 2] == (byte)'\r' && data[data.Length - 1] == (byte)'\n' && result.Length == data.Length - 2 && result.SequenceEqual(data.Take(data.Length - 2)))
                {
                    // acceptable
                }
                else
                {
                    Assert.Equal(data, result); // rethrow with helpful diff
                }
            }
        }

        [Fact]
        public async Task Uidl_Lists_Uids()
        {
            await AddRawMessage(Encoding.ASCII.GetBytes("a"));
            await AddRawMessage(Encoding.ASCII.GetBytes("b"));

            var (ctx, ms) = await CreateAuthenticatedContext();
            var handler = new UidlCommand();

            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            var outStr = ReadOutput(ms);
            Assert.Contains("+OK", outStr);
            Assert.Contains("1 ", outStr);
            Assert.Contains("2 ", outStr);
            Assert.Contains(".\r\n", outStr);
        }

        [Fact]
        public async Task Dele_Deletes_Message()
        {
            // Etap 9: DELE tylko po włączeniu Pop3DeleteEnabled; usunięcie przy QUIT (RFC 1939).
            var id = await AddRawMessage(Encoding.ASCII.GetBytes("x"));

            var (ctx, ms) = await CreateAuthenticatedContext(new ServerOptions { Pop3DeleteEnabled = true });
            var handler = new DeleCommand();

            await handler.ExecuteAsync(ctx, "1", CancellationToken.None);
            var outStr = ReadOutput(ms);
            Assert.Contains("+OK", outStr);
            Assert.NotNull(world.Find(id));

            await Assert.ThrowsAsync<OperationCanceledException>(() => new QuitCommand().ExecuteAsync(ctx, null, CancellationToken.None));
            Assert.Null(world.Find(id));
        }

        [Fact]
        public async Task Dele_IsRejected_WhenPop3DeleteIsDisabled()
        {
            var id = await AddRawMessage(Encoding.ASCII.GetBytes("x"));

            var (ctx, ms) = await CreateAuthenticatedContext();
            await new DeleCommand().ExecuteAsync(ctx, "1", CancellationToken.None);
            Assert.StartsWith("-ERR", ReadOutput(ms));

            await Assert.ThrowsAsync<OperationCanceledException>(() => new QuitCommand().ExecuteAsync(ctx, null, CancellationToken.None));
            Assert.NotNull(world.Find(id));
        }

        [Fact]
        public async Task Top_Returns_Headers_And_Requested_Body_Lines()
        {
            await AddRawMessage(Encoding.ASCII.GetBytes("Subject: t\r\nX: y\r\n\r\nline1\r\n.line2\r\nline3\r\n"));

            var (ctx, ms) = await CreateAuthenticatedContext();
            await new TopCommand().ExecuteAsync(ctx, "1 2", CancellationToken.None);
            Assert.Equal("+OK top of message follows\r\nSubject: t\r\nX: y\r\n\r\nline1\r\n..line2\r\n.\r\n", ReadOutput(ms));

            ms.SetLength(0);
            await new TopCommand().ExecuteAsync(ctx, "1", CancellationToken.None);
            Assert.StartsWith("-ERR", ReadOutput(ms));
        }

        [Theory]
        [InlineData("H: 1\r\n\r\nb1\r\nb2\r\n", 0, "H: 1\r\n\r\n")]
        [InlineData("H: 1\r\n\r\nb1\r\nb2\r\n", 1, "H: 1\r\n\r\nb1\r\n")]
        [InlineData("H: 1\r\n\r\nb1\r\nb2\r\n", 10, "H: 1\r\n\r\nb1\r\nb2\r\n")]
        [InlineData("H: 1\n\nb1\nb2\n", 1, "H: 1\n\nb1\n")]
        [InlineData("H: 1\r\nH: 2", 0, "H: 1\r\nH: 2")]
        public void Top_Cut_KeepsHeadersAndBodyLines(string message, int lines, string expected)
        {
            Assert.Equal(expected, Encoding.ASCII.GetString(TopCommand.Cut(Encoding.ASCII.GetBytes(message), lines)));
        }

        [Fact]
        public async Task Rset_Returns_OK()
        {
            var (ctx, ms) = await CreateAuthenticatedContext();
            var handler = new RsetCommand();

            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            var outStr = ReadOutput(ms);
            Assert.Contains("+OK", outStr);
        }

        [Fact]
        public async Task Quit_Sends_Goodbye_And_Ends()
        {
            var (ctx, ms) = CreateContext();
            var handler = new QuitCommand();

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await handler.ExecuteAsync(ctx, null, CancellationToken.None));
            var outStr = ReadOutput(ms);
            Assert.Contains("+OK", outStr);
        }

        [Fact]
        public async Task Capa_Advertises_Stls_Based_On_Options()
        {
            var (ctx, ms) = CreateContext(options: new ServerOptions { Pop3TlsMode = TlsMode.StartTls });
            var handler = new CapaCommand();

            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            await ctx.Writer.FlushAsync();
            var outStr = ReadOutput(ms);
            Assert.Contains("UIDL", outStr);
            Assert.Contains("STLS", outStr);

            // Without TLS — create a fresh context and read from its stream
            var (ctx2, ms2) = CreateContext(options: new ServerOptions { Pop3TlsMode = TlsMode.None });
            await new CapaCommand().ExecuteAsync(ctx2, null, CancellationToken.None);
            await ctx2.Writer.FlushAsync();
            var outStr2 = ReadOutput(ms2);
            Assert.Contains("UIDL", outStr2);
            Assert.DoesNotContain("STLS", outStr2);
        }

        [Fact]
        public async Task Stls_IsRejected_When_Pop3Mode_Is_ImplicitTls()
        {
            var (ctx, ms) = CreateContext(options: new ServerOptions { Pop3TlsMode = TlsMode.ImplicitTls });
            var handler = new StlsCommand();

            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            await ctx.Writer.FlushAsync();

            var outStr = ReadOutput(ms);
            Assert.StartsWith("-ERR", outStr);
            Assert.Contains("STLS not supported", outStr);
        }

        [Fact]
        public async Task Capa_DoesNotAdvertise_Stls_When_Pop3Mode_Is_ImplicitTls()
        {
            var (ctx, ms) = CreateContext(options: new ServerOptions { Pop3TlsMode = TlsMode.ImplicitTls });
            var handler = new CapaCommand();

            await handler.ExecuteAsync(ctx, null, CancellationToken.None);
            await ctx.Writer.FlushAsync();
            var outStr = ReadOutput(ms);

            Assert.Contains("UIDL", outStr);
            Assert.DoesNotContain("STLS", outStr);
        }
    }
}
