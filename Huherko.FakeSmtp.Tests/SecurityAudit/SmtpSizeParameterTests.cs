using System.Threading.Tasks;
using AwesomeAssertions;
using NSubstitute;
using Rnwood.SmtpServer;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (SA-010): MAIL FROM SIZE above the limit must be refused (552), not silently ignored.</summary>
    public class SmtpSizeParameterTests
    {
        private sealed class AsyncRefusingProcessor : IParameterProcessor
        {
            public async Task SetParameter(IConnection connection, string key, string value)
            {
                await Task.Yield();
                throw new SmtpServerException(new SmtpResponse(StandardSmtpResponseCode.ExceededStorageAllocation, "too large"));
            }
        }

        [Fact]
        public async Task AsynchronousParameterRefusal_ReachesTheCaller()
        {
            var map = new ParameterProcessorMap();
            map.SetProcessor("SIZE", new AsyncRefusingProcessor());

            await FluentActions.Awaiting(() => map.Process(Substitute.For<IConnection>(), new[] { "SIZE=99999999" }, true))
                .Should().ThrowAsync<SmtpServerException>();
        }
    }
}
