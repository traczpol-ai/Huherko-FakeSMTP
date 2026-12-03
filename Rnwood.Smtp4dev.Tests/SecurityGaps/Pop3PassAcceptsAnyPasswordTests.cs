using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server.Pop3;
using Rnwood.Smtp4dev.Server.Pop3.CommandHandlers;
using Rnwood.Smtp4dev.Server.Settings;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// LUKA: POP3 PASS nie weryfikuje hasła. Każde niepuste hasło uwierzytelnia sesję,
    /// a przy AuthenticationRequired=true sesja dostaje mailbox domyślny wskazanego użytkownika.
    /// Docelowo (etap 9, POP3 login z DB): złe hasło = "-ERR", brak dostępu do skrzynki.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 9")]
    [Trait(SecurityGapTraits.GapRequirement, "POP3-PASS")]
    public class Pop3PassAcceptsAnyPasswordTests
    {
        private static (Pop3SessionContext ctx, MemoryStream ms) CreateContext(IMessagesRepository repo, ServerOptions options)
        {
            var ms = new MemoryStream();
            var writer = new StreamWriter(ms, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            var reader = new StreamReader(ms, Encoding.ASCII);
            var loggerFactory = LoggerFactory.Create(b => { });

            var ctx = new Pop3SessionContext
            {
                Stream = ms,
                Writer = writer,
                Reader = reader,
                MessagesRepository = repo,
                Logger = loggerFactory.CreateLogger<Pop3SessionContext>(),
                Options = options,
                CancellationToken = CancellationToken.None
            };
            return (ctx, ms);
        }

        private static ServerOptions OptionsWithAlice() => new ServerOptions
        {
            AuthenticationRequired = true,
            Users = new[] { new UserOptions { Username = "alice", Password = "correct-password", DefaultMailbox = "AliceBox" } },
        };

        [Fact]
        public async Task SecurityGap_Pop3Pass_WithWrongPassword_IsAccepted()
        {
            var (ctx, ms) = CreateContext(Substitute.For<IMessagesRepository>(), OptionsWithAlice());

            await new UserCommand().ExecuteAsync(ctx, "alice", CancellationToken.None);
            ms.SetLength(0);
            await new PassCommand().ExecuteAsync(ctx, "definitely-wrong-password", CancellationToken.None);

            // OBECNIE: "+OK" i sesja uwierzytelniona. DOCELOWO: "-ERR" i Authenticated == false.
            Assert.StartsWith("+OK", Encoding.ASCII.GetString(ms.ToArray()));
            Assert.True(ctx.Authenticated);
        }

        [Fact]
        public async Task SecurityGap_Pop3Pass_ForUnknownUser_IsAccepted()
        {
            var (ctx, ms) = CreateContext(Substitute.For<IMessagesRepository>(), OptionsWithAlice());

            await new UserCommand().ExecuteAsync(ctx, "nobody-configured", CancellationToken.None);
            ms.SetLength(0);
            await new PassCommand().ExecuteAsync(ctx, "anything", CancellationToken.None);

            // OBECNIE: nieznany użytkownik też przechodzi. DOCELOWO: "-ERR".
            Assert.StartsWith("+OK", Encoding.ASCII.GetString(ms.ToArray()));
            Assert.True(ctx.Authenticated);
        }

        [Fact]
        public async Task SecurityGap_Pop3Retr_AfterWrongPassword_ReturnsVictimsMailboxMessage()
        {
            var aliceMessage = new Message
            {
                Id = Guid.NewGuid(),
                Data = Encoding.ASCII.GetBytes("Subject: alice-secret\r\n\r\nbody of alice\r\n"),
            };
            var repo = Substitute.For<IMessagesRepository>();
            repo.GetAllMessages(Arg.Any<bool>()).Returns(_ => new[] { aliceMessage }.AsQueryable());
            repo.GetMessages("AliceBox", "INBOX", Arg.Any<bool>()).Returns(_ => new[] { aliceMessage }.AsQueryable());
            repo.GetMessages(Arg.Is<string>(n => n != "AliceBox"), Arg.Any<string>(), Arg.Any<bool>()).Returns(_ => Array.Empty<Message>().AsQueryable());

            var (ctx, ms) = CreateContext(repo, OptionsWithAlice());

            await new UserCommand().ExecuteAsync(ctx, "alice", CancellationToken.None);
            await new PassCommand().ExecuteAsync(ctx, "definitely-wrong-password", CancellationToken.None);
            ms.SetLength(0);
            await new RetrCommand().ExecuteAsync(ctx, "1", CancellationToken.None);
            await ctx.Writer.FlushAsync();

            // OBECNIE: atakujący bez hasła czyta wiadomość z mailboxa alice. DOCELOWO: brak dostępu.
            var output = Encoding.ASCII.GetString(ms.ToArray());
            Assert.StartsWith("+OK", output);
            Assert.Contains("alice-secret", output);
        }
    }
}
