using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Search;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Huherko.FakeSmtp.DbModel.Projections;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>Etap 10 (ADR-062): API przeglądania wiadomości: załączniki, filtr nieprzeczytanych, zakres i stronicowanie.</summary>
    public class MessageApiTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;
        private Guid shared;
        private Guid withAttachment;
        private Guid foreign;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            shared = await world.AddMessage("shared", new[] { "team@example.com" });
            withAttachment = await world.AddMessage("with attachment", new[] { "team@example.com" }, withAttachment: true);
            foreign = await world.AddMessage("foreign", new[] { "other@example.com" });
        }

        [Fact]
        public async Task Attachments_AreListedFlat_WithTypeAndDownloadUrl()
        {
            await Seed();
            var attachments = await world.MessagesControllerFor(alice).GetAttachments(withAttachment);

            attachments.Should().NotBeEmpty();
            attachments.Should().OnlyContain(a => !string.IsNullOrEmpty(a.PartId) && !string.IsNullOrEmpty(a.ContentType));
            attachments.Should().OnlyContain(a => a.Url.StartsWith($"api/messages/{withAttachment}/part/"));
            (await world.MessagesControllerFor(alice).GetAttachments(shared)).Should().BeEmpty();
        }

        [Fact]
        public async Task Attachments_OfMessageOutsideScope_LookLikeMissingMessage()
        {
            await Seed();
            Func<Task> act = () => world.MessagesControllerFor(alice).GetAttachments(foreign);
            await act.Should().ThrowAsync<FileNotFoundException>();
        }

        [Fact]
        public async Task UnreadFilter_UsesTheCallersOwnReadState()
        {
            await Seed();
            await world.MessagesControllerFor(alice, userFolders: true).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });

            async Task<string[]> Subjects(AppUser user, bool unread) =>
                (await world.MessagesControllerFor(user, userFolders: true).GetSummaries(null, "Default", "INBOX", "receivedDate", true, 1, 50, new MessageSearchQuery { Unread = unread }))
                    .Results.Select(r => r.Subject).OrderBy(s => s, StringComparer.Ordinal).ToArray();

            (await Subjects(alice, true)).Should().Equal("with attachment");
            (await Subjects(alice, false)).Should().Equal("shared");
            (await Subjects(bob, true)).Should().Equal("shared", "with attachment");
            (await Subjects(bob, false)).Should().BeEmpty("Bob nie przeczytał niczego, a stan Alice go nie dotyczy");
        }

        [Fact]
        public async Task Listing_IsPaged_AndRejectsInvalidParameters()
        {
            await Seed();
            var controller = world.MessagesControllerFor(alice);
            var first = await controller.GetSummaries(null, "Default", "INBOX", "receivedDate", true, 1, 1, null);
            first.Results.Should().HaveCount(1);
            first.RowCount.Should().Be(2, "tylko wiadomości w zakresie Alice");
            first.PageCount.Should().Be(2);

            var error = await Assert.ThrowsAsync<InvalidSearchQueryException>(() => world.MessagesControllerFor(alice).GetSummaries(null, "Default", "INBOX", "receivedDate", true, 0, 1000, null));
            error.Errors.Keys.Should().BeEquivalentTo(new[] { "page", "pageSize" });
        }
    }
}
