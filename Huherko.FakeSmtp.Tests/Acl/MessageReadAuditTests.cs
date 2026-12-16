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

        private System.Collections.Generic.List<AuditEvent> Reads() =>
            world.AuditEvents().Where(e => e.Action == AuditActions.MessageRead).ToList();

        private System.Collections.Generic.List<AuditEvent> AdminReads() =>
            world.AuditEvents().Where(e => e.Action == AuditActions.MessageAdminRead).ToList();

        [Fact]
        public async Task UserOpeningOwnMessage_IsAudited_WithMetadataOnly()
        {
            await Seed();

            await world.MessagesControllerFor(alice).GetMessage(toAlice);

            var entry = Reads().Should().ContainSingle().Which;
            entry.ActorName.Should().Be("alice");
            entry.TargetId.Should().Be(toAlice.ToString());
            entry.TargetName.Should().Be("secret-for-alice");
            entry.DetailsJson.Should().Contain("\"kind\":\"view\"").And.Contain("\"mailbox\"").And.Contain("\"from\"");
            entry.DetailsJson.Should().NotContain("Body", "the audit never contains the message content");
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

            Reads().Should().ContainSingle().Which.TargetId.Should().Be(toAdmin.ToString());
            AdminReads().Should().ContainSingle().Which.TargetId.Should().Be(toAlice.ToString());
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
            entry.DetailsJson.Should().Contain("\"kind\":\"list\"").And.Contain("\"count\":2");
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

            Reads().Where(e => e.ActorName == "alice").Should().HaveCount(2).And.OnlyContain(e => e.DetailsJson.Contains("\"kind\":\"export\""));
            Reads().Where(e => e.ActorName == "root").Should().ContainSingle().Which.TargetId.Should().Be(toAdmin.ToString());
            AdminReads().Should().ContainSingle().Which.TargetId.Should().Be(toAlice.ToString());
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
            entry.DetailsJson.Should().Contain("\"kind\":\"fetch\"");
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
            entry.DetailsJson.Should().Contain("\"count\":61");
            System.Text.RegularExpressions.Regex.Matches(entry.DetailsJson, "[0-9a-f]{8}-[0-9a-f]{4}-").Count.Should().BeLessOrEqualTo(AuditDetails.MaxListItems);
        }

        [Fact]
        public async Task ReadActionIsListedAsFilterValue_InMessageCategory()
        {
            AuditActions.All.Should().Contain(AuditActions.MessageRead);
            AuditActions.CategoryOf(AuditActions.MessageRead).Should().Be("message");
            await Task.CompletedTask;
        }
    }
}
