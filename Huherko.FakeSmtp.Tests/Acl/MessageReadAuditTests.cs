using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-088: odczyt każdej wiadomości przez każde konto jest audytowany (metadane, bez treści, bez zalewania logu).</summary>
    public class MessageReadAuditTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private AppUser alice;
        private AppUser bob;
        private AppUser admin;
        private Guid toAlice;
        private Guid toBob;
        private Guid toAdmin;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = world.CreateUser("root", Role.AdministratorId, rules: (AccessRuleType.RECIPIENT_EMAIL, "root@example.com"));
            toAlice = await world.AddMessage("secret-for-alice", new[] { "alice@example.com" }, withAttachment: true);
            toBob = await world.AddMessage("for-bob", new[] { "bob@example.com" });
            toAdmin = await world.AddMessage("for-root", new[] { "root@example.com" });
        }

        private System.Collections.Generic.List<MessageReadEvent> Reads() =>
            world.MessageReadEvents().Where(e => !e.AdminOnly).ToList();

        private System.Collections.Generic.List<MessageReadEvent> AdminReads() =>
            world.MessageReadEvents().Where(e => e.AdminOnly).ToList();

        [Fact]
        public async Task UserOpeningOwnMessage_IsAudited_WithMetadataOnly()
        {
            await Seed();

            await world.MessagesControllerFor(alice).GetMessage(toAlice);

            var entry = Reads().Should().ContainSingle().Which;
            entry.ActorName.Should().Be("alice");
            entry.MessageId.Should().Be(toAlice.ToString());
            entry.Subject.Should().Be("secret-for-alice");
            entry.Kind.Should().Be("view");
            entry.Mailbox.Should().NotBeNull();
            entry.FromAddress.Should().NotBeNull();
            AdminReads().Should().BeEmpty();
        }

        [Fact]
        public async Task SeveralRequestsForOneMessage_ProduceOneEntry_AndAnotherUserGetsHisOwn()
        {
            await Seed();
            var controller = world.MessagesControllerFor(alice);

            await controller.GetMessage(toAlice);
            await controller.GetAttachments(toAlice);
            await controller.GetMessageSource(toAlice);
            await controller.GetMessageSourceRaw(toAlice);
            await controller.DownloadMessage(toAlice);
            await world.MessagesControllerFor(bob).GetMessage(toBob);

            Reads().Should().HaveCount(2);
            Reads().Select(e => e.ActorName).Should().BeEquivalentTo(new[] { "alice", "bob" });
        }

        [Fact]
        public async Task AdminReadingOwnMessage_IsReadEntry_AndForeignMessage_IsAdminReadEntry_NotBoth()
        {
            await Seed();

            await world.MessagesControllerFor(admin).GetMessage(toAdmin);
            await world.MessagesControllerFor(admin).GetMessage(toAlice);

            Reads().Should().ContainSingle().Which.MessageId.Should().Be(toAdmin.ToString());
            AdminReads().Should().ContainSingle().Which.MessageId.Should().Be(toAlice.ToString());
        }

        [Fact]
        public async Task OutOfScopeAndMissingMessages_AreNotAudited()
        {
            await Seed();

            Func<Task> denied = () => world.MessagesControllerFor(alice).GetMessage(toBob);
            await denied.Should().ThrowAsync<System.IO.FileNotFoundException>();
            Func<Task> missing = () => world.MessagesControllerFor(alice).GetMessage(Guid.NewGuid());
            await missing.Should().ThrowAsync<System.IO.FileNotFoundException>();

            Reads().Should().BeEmpty();
            AdminReads().Should().BeEmpty();
        }

        [Fact]
        public async Task UserList_IsOneAggregatedEntryPerFolderAndWindow_NotPerRow()
        {
            await Seed();
            await world.AddMessage("another-for-alice", new[] { "alice@example.com" });

            await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);
            await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);

            var entry = Reads().Should().ContainSingle().Which;
            entry.Kind.Should().Be("list");
            entry.MessageCount.Should().Be(2);
            entry.DetailsJson.Should().Contain("messageIds");
        }

        [Fact]
        public async Task EmptyList_IsNotAudited()
        {
            await Seed();
            var nobody = world.CreateUser("nobody");

            await world.MessagesControllerFor(nobody).GetSummaries(null, pageSize: 50);

            Reads().Should().BeEmpty();
        }

        [Fact]
        public async Task Export_IsAudited_EveryTime_ForUserAndAdmin()
        {
            await Seed();
            var request = new MessageTransferController.ExportRequest { Ids = new[] { toAlice }, Format = "eml" };

            await world.TransferControllerFor(alice).Export(request);
            await world.TransferControllerFor(alice).Export(request);
            await world.TransferControllerFor(admin).Export(new MessageTransferController.ExportRequest { Ids = new[] { toAdmin, toAlice }, Format = "eml" });

            Reads().Where(e => e.ActorName == "alice").Should().HaveCount(2).And.OnlyContain(e => e.Kind == "export");
            Reads().Where(e => e.ActorName == "root").Should().ContainSingle().Which.MessageId.Should().Be(toAdmin.ToString());
            AdminReads().Should().ContainSingle().Which.MessageId.Should().Be(toAlice.ToString());
        }

        [Fact]
        public async Task ExplicitChannelAndSource_AreRecorded_ForImapAndPop3Style_Fetch()
        {
            await Seed();
            var access = new MessageAccessService(world.NewContext());
            var principal = await access.GetPrincipalAsync(alice.Id);

            await MessageReadAudit.RecordAsync(access, world.AuditLogFor(), principal, new[] { toAlice }, MessageReadAudit.Kinds.Fetch,
                actorId: alice.Id, actorName: "alice", channel: AuditChannels.Imap, sourceIp: "10.1.2.3");
            await MessageReadAudit.RecordAsync(access, world.AuditLogFor(), principal, new[] { toAlice }, MessageReadAudit.Kinds.Fetch,
                actorId: alice.Id, actorName: "alice", channel: AuditChannels.Imap, sourceIp: "10.1.2.3");

            var entry = Reads().Should().ContainSingle("the second fetch falls into the 10 minute window").Which;
            entry.Channel.Should().Be(AuditChannels.Imap);
            entry.SourceIp.Should().Be("10.1.2.3");
            entry.ActorName.Should().Be("alice");
            entry.Kind.Should().Be("fetch");
        }

        [Fact]
        public async Task FetchOfManyMessages_IsOneAggregatedEntry_WithCappedIdList()
        {
            await Seed();
            var access = new MessageAccessService(world.NewContext());
            var principal = await access.GetPrincipalAsync(alice.Id);
            var ids = new System.Collections.Generic.List<Guid> { toAlice };
            for (int i = 0; i < 60; i++)
            {
                ids.Add(await world.AddMessage("bulk-" + i, new[] { "alice@example.com" }));
            }

            await MessageReadAudit.RecordAsync(access, world.AuditLogFor(), principal, ids, MessageReadAudit.Kinds.Fetch,
                actorId: alice.Id, actorName: "alice", channel: AuditChannels.Imap);

            var entry = Reads().Should().ContainSingle().Which;
            entry.MessageCount.Should().Be(61);
            System.Text.RegularExpressions.Regex.Matches(entry.DetailsJson, "[0-9a-f]{8}-[0-9a-f]{4}-").Count.Should().BeLessThanOrEqualTo(AuditDetails.MaxListItems);
        }

        [Fact]
        public async Task Reads_AreNotWrittenToTheMainAuditLog()
        {
            await Seed();

            await world.MessagesControllerFor(alice).GetMessage(toAlice);
            await world.MessagesControllerFor(admin).GetMessage(toAlice);
            await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);

            world.MessageReadEvents().Should().NotBeEmpty();
            world.AuditEvents().Should().NotContain(e => e.Action.StartsWith("message.read") || e.Action == AuditActions.MessageAdminRead);
        }

        [Fact]
        public async Task Search_FiltersByReaderKindScopeAndText_AndExportsCsv()
        {
            await Seed();
            await world.MessagesControllerFor(alice).GetMessage(toAlice);
            await world.MessagesControllerFor(admin).GetMessage(toAlice);
            await world.MessagesControllerFor(admin).GetSummaries(null, pageSize: 50);

            using var context = world.NewContext();
            var reader = new MessageReadLogReader(context);

            (await reader.SearchAsync(new MessageReadLogQuery { Actor = "ALI" })).Items.Should().ContainSingle().Which.ActorName.Should().Be("alice");
            (await reader.SearchAsync(new MessageReadLogQuery { AdminOnly = true })).Items.Should().OnlyContain(i => i.AdminOnly && i.ActorName == "root");
            (await reader.SearchAsync(new MessageReadLogQuery { Kind = "list" })).Items.Should().OnlyContain(i => i.Kind == "list");
            (await reader.SearchAsync(new MessageReadLogQuery { Text = "secret-for" })).Total.Should().Be(2);
            (await reader.SearchAsync(new MessageReadLogQuery { MessageId = toAlice.ToString() })).Total.Should().BeGreaterThanOrEqualTo(2);
            (await reader.SearchAsync(new MessageReadLogQuery { Page = 1, PageSize = 1 })).Items.Should().HaveCount(1);
            new MessageReadLogQuery { Kind = "bogus" }.Validate().Should().ContainKey("kind");
            new MessageReadLogQuery { PageSize = 0 }.Validate().Should().ContainKey("pageSize");

            var (csv, rows, truncated) = await reader.ExportCsvAsync(new MessageReadLogQuery());
            rows.Should().Be(world.MessageReadEvents().Count);
            truncated.Should().BeFalse();
            csv.Should().StartWith("Id,TimestampUtc,ActorUserId,ActorName,Channel,SourceIp,Kind,AdminOnly").And.Contain("secret-for-alice");
        }
    }
}
