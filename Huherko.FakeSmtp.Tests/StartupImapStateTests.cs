using System;
using System.Linq;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests
{
    public class StartupImapStateTests : IDisposable
    {
        private readonly SqliteInMemory sqliteForTesting = new();

        [Fact]
        public void EnsureImapStateInitializedPreservesHighWaterMarkWhenNoMessagesRemain()
        {
            using var context = new FakeSmtpDbContext(sqliteForTesting.ContextOptions);
            context.ImapState.Single(state => state.Id == Guid.Empty).LastUid = 42;
            context.SaveChanges();

            Startup.EnsureImapStateInitialized(context);

            Assert.Equal(42, context.ImapState.Single().LastUid);
        }

        public void Dispose()
        {
            sqliteForTesting.Dispose();
        }
    }
}
