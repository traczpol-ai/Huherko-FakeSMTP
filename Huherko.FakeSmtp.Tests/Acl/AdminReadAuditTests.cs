using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-082: odczyt cudzych wiadomości przez administratora jest audytowany (bez treści, bez spamu).</summary>
    public class AdminReadAuditTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private AppUser alice;
        private AppUser admin;
        private Guid toAlice;
        private Guid toAdmin;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            admin = world.CreateUser("root", Role.AdministratorId, rules: (AccessRuleType.RECIPIENT_EMAIL, "root@example.com"));
            toAlice = await world.AddMessage("secret-for-alice", new[] { "alice@example.com" }, withAttachment: true);
            toAdmin = await world.AddMessage("for-root", new[] { "root@example.com" });
        }

        // ADR-088: odczyty są w osobnym logu; "admin read" to wpis z AdminOnly.
        private System.Collections.Generic.List<MessageReadEvent> Reads() =>
            world.MessageReadEvents().Where(e => e.AdminOnly).ToList();

        [Fact]
        public async Task AdminOpeningSomeoneElsesMessage_IsAudited_WithMetadataOnly()
        {
            await Seed();
            var controller = world.MessagesControllerFor(admin);

            await controller.GetMessage(toAlice);

            var entry = Reads().Should().ContainSingle().Which;
            entry.Kind.Should().Be("view");
            entry.FromAddress.Should().NotBeNull();
            entry.Mailbox.Should().NotBeNull();
            entry.Subject.Should().Be("secret-for-alice");
            entry.MessageId.Should().Be(toAlice.ToString());
            entry.ActorName.Should().Be("root");
        }

        [Fact]
        public async Task SeveralRequestsForOneMessage_ProduceOneEntry()
        {
            await Seed();
            var controller = world.MessagesControllerFor(admin);

            await controller.GetMessage(toAlice);
            await controller.GetAttachments(toAlice);
            await controller.GetMessageSource(toAlice);
            await controller.GetMessageSourceRaw(toAlice);
            await world.MessagesControllerFor(admin).GetMessage(toAlice);

            Reads().Should().ContainSingle();
        }

        [Fact]
        public async Task AdminReadingOwnMessage_AndUserReadingOwnMessage_AreNotAudited()
        {
            await Seed();

            await world.MessagesControllerFor(admin).GetMessage(toAdmin);
            await world.MessagesControllerFor(alice).GetMessage(toAlice);

            Reads().Should().BeEmpty("the administrator's own scope (rules) and a user's own messages are not 'someone else's'");
        }

        [Fact]
        public async Task AdminOpeningMissingMessage_IsNotAudited()
        {
            await Seed();
            Func<Task> act = () => world.MessagesControllerFor(admin).GetMessage(Guid.NewGuid());
            await act.Should().ThrowAsync<System.IO.FileNotFoundException>();
            Reads().Should().BeEmpty();
        }

        [Fact]
        public async Task AdminList_IsOneAggregatedEntryPerFolderAndWindow_NotPerRow()
        {
            await Seed();
            await world.AddMessage("another-for-alice", new[] { "alice@example.com" });

            await world.MessagesControllerFor(admin).GetSummaries(null, pageSize: 50);
            await world.MessagesControllerFor(admin).GetSummaries(null, pageSize: 50);

            var entry = Reads().Should().ContainSingle().Which;
            entry.Kind.Should().Be("list");
            entry.MessageCount.Should().Be(2);
        }

        [Fact]
        public async Task UserList_IsNotAudited()
        {
            await Seed();
            await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);
            Reads().Should().BeEmpty();
        }

        [Fact]
        public async Task AdminExportOfOthersMessages_IsAudited_EveryTime()
        {
            await Seed();
            var request = new MessageTransferController.ExportRequest { Ids = new[] { toAlice, toAdmin }, Format = "eml" };

            await world.TransferControllerFor(admin).Export(request);
            await world.TransferControllerFor(admin).Export(request);
            await world.TransferControllerFor(alice).Export(new MessageTransferController.ExportRequest { Ids = new[] { toAlice }, Format = "eml" });

            var reads = Reads();
            reads.Should().HaveCount(2).And.OnlyContain(e => e.Kind == "export");
            reads.Should().OnlyContain(e => e.ActorName == "root");
        }

        [Fact]
        public async Task AdminAccessGrantedToMessage_CountsAsOwnScope()
        {
            await Seed();
            using (var context = world.NewContext())
            {
                context.Set<MessageAccessGrant>().Add(new MessageAccessGrant { MessageId = toAlice, UserId = admin.Id });
                context.SaveChanges();
            }

            await world.MessagesControllerFor(admin).GetMessage(toAlice);
            Reads().Should().BeEmpty();
        }
    }
}
