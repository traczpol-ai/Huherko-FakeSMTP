using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-058: stan przeczytania jest indywidualny; zmiana jednego użytkownika nie dotyka pozostałych.</summary>
    public class UserReadStateTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;
        private Guid shared;
        private Guid sharedToo;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            shared = await world.AddMessage("shared", new[] { "team@example.com" });
            sharedToo = await world.AddMessage("shared-too", new[] { "team@example.com" });
        }

        [Fact]
        public async Task MarkRead_ByAlice_DoesNotChangeBob_AndDoesNotTouchMessageRow()
        {
            await Seed();

            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });

            world.IsUnreadFor(shared, alice).Should().BeFalse();
            world.IsUnreadFor(shared, bob).Should().BeTrue("Bob zachowuje własny stan przeczytania");
            world.IsUnreadFor(sharedToo, alice).Should().BeTrue("niezaznaczona wiadomość zostaje nieprzeczytana");
            world.Find(shared).IsUnread.Should().BeTrue("stan początkowy wiadomości nie jest zmieniany");
        }

        [Fact]
        public async Task MarkAllRead_ByAlice_LeavesBobUnread_AndStatesAreIndependentBothWays()
        {
            await Seed();

            await world.MessagesControllerFor(alice).MarkAllRead("Default");
            world.IsUnreadFor(shared, alice).Should().BeFalse();
            world.IsUnreadFor(sharedToo, alice).Should().BeFalse();
            world.IsUnreadFor(shared, bob).Should().BeTrue();

            await world.MessagesControllerFor(bob).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });
            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared }, Read = false });

            world.IsUnreadFor(shared, alice).Should().BeTrue();
            world.IsUnreadFor(shared, bob).Should().BeFalse("zmiana Alice nie cofa przeczytania u Boba");
            world.IsUnreadFor(sharedToo, bob).Should().BeTrue();
        }

        [Fact]
        public async Task Listing_And_Counts_UseTheCallersState()
        {
            await Seed();
            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });

            var aliceRows = await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);
            var bobRows = await world.MessagesControllerFor(bob).GetSummaries(null, pageSize: 50);

            aliceRows.Results.Single(r => r.Subject == "shared").IsUnread.Should().BeFalse();
            aliceRows.Results.Single(r => r.Subject == "shared-too").IsUnread.Should().BeTrue();
            bobRows.Results.Should().OnlyContain(r => r.IsUnread);

            (await world.MessagesControllerFor(alice).GetCounts()).Single().Unread.Should().Be(1);
            (await world.MessagesControllerFor(bob).GetCounts()).Single().Unread.Should().Be(2);
        }

        [Fact]
        public async Task DeletingAMessage_RemovesItsStates()
        {
            await Seed();
            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });

            await world.MessagesControllerFor(alice).Delete(shared);

            using var context = world.NewContext();
            context.UserMessageStates.Count(s => s.MessageId == shared).Should().Be(0);
        }
    }
}
