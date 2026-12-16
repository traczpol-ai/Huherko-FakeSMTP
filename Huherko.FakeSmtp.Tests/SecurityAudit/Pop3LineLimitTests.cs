using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Pop3;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (SA-011): the POP3 command reader is bounded (it used to buffer a line of any length).</summary>
    public class Pop3LineLimitTests
    {
        private static (Pop3SessionContext Context, MemoryStream Output) Create(byte[] input)
        {
            var output = new MemoryStream();
            var context = new Pop3SessionContext
            {
                Stream = new MemoryStream(input),
                Writer = new StreamWriter(output, new ASCIIEncoding()) { NewLine = "\r\n", AutoFlush = true },
                CancellationToken = CancellationToken.None,
            };
            return (context, output);
        }

        [Fact]
        public async Task NormalLine_IsReturnedWithoutTerminator()
        {
            var (ctx, _) = Create(Encoding.ASCII.GetBytes("USER alice\r\nPASS x\r\n"));

            (await ctx.ReadLineAsync()).Should().Be("USER alice");
            (await ctx.ReadLineAsync()).Should().Be("PASS x");
        }

        [Fact]
        public async Task LineWithoutTerminatorOverTheLimit_IsRefusedAndTheSessionEnds()
        {
            var (ctx, output) = Create(Encoding.ASCII.GetBytes(new string('A', Pop3SessionContext.MaxLineLength + 100)));

            (await ctx.ReadLineAsync()).Should().BeNull();

            Encoding.ASCII.GetString(output.ToArray()).Should().StartWith("-ERR Line too long");
        }

        [Fact]
        public async Task LineExactlyAtTheLimit_IsAccepted()
        {
            string line = new string('B', Pop3SessionContext.MaxLineLength - 2);
            var (ctx, _) = Create(Encoding.ASCII.GetBytes(line + "\r\n"));

            (await ctx.ReadLineAsync()).Should().Be(line);
        }
    }
}
