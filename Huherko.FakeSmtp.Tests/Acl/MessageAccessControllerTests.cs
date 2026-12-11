using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 6 (ADR-023): ACL w Web API na dwóch użytkownikach z różnymi regułami. Każdy endpoint <c>{id}</c> zwraca
    /// dla wiadomości spoza zakresu dokładnie to samo co dla nieistniejącej (404 przez FileNotFoundException),
    /// listy, liczniki, mailboxy i foldery są liczone po zakresie, a zmiany (przeczytane, usuwanie) działają tylko
    /// w zakresie.
    /// </summary>
    public class MessageAccessControllerTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private AppUser alice;
        private AppUser bob;
        private AppUser admin;
        private Guid toAlice;
        private Guid toBob;
        private Guid toBoth;
        private Guid secret;
        private Guid bobArchived;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
            toAlice = await world.AddMessage("for-alice", new[] { "alice@example.com" }, withAttachment: true);
            toBob = await world.AddMessage("for-bob", new[] { "bob@example.com" }, withAttachment: true);
            toBoth = await world.AddMessage("for-both", new[] { "alice@example.com", "bob@example.com" });
            secret = await world.AddMessage("for-carol", new[] { "carol@example.com" }, mailboxName: "Secret");
            bobArchived = await world.AddMessage("bob-archived", new[] { "bob@example.com" }, folderName: "Archive");
        }

        private static string[] Subjects(PagedResult<MessageSummary> page) => page.Results.Select(r => r.Subject).OrderBy(s => s).ToArray();

        // --- Listy i liczniki ---

        [Fact]
        public async Task GetSummaries_EachUserSeesOnlyOwnScope_AndRowCountIsAfterScope()
        {
            await Seed();

            var forAlice = await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);
            Subjects(forAlice).Should().Equal("for-alice", "for-both");
            forAlice.RowCount.Should().Be(2);

            var forBob = await world.MessagesControllerFor(bob).GetSummaries(null, pageSize: 50);
            Subjects(forBob).Should().Equal("for-bob", "for-both");
            forBob.RowCount.Should().Be(2);

            var forAdmin = await world.MessagesControllerFor(admin).GetSummaries(null, pageSize: 50);
            Subjects(forAdmin).Should().Equal("for-alice", "for-bob", "for-both");
        }

        [Fact]
        public async Task GetSummaries_SearchAndPaging_DoNotRevealOtherUsersMessages()
        {
            await Seed();
            var controller = world.MessagesControllerFor(alice);

            var search = await controller.GetSummaries("for-bob", pageSize: 50);
            search.RowCount.Should().Be(0);
            search.Results.Should().BeEmpty();

            var page = await world.MessagesControllerFor(alice).GetSummaries(null, page: 1, pageSize: 1);
            page.RowCount.Should().Be(2);
            page.PageCount.Should().Be(2);

            var otherMailbox = await world.MessagesControllerFor(alice).GetSummaries(null, mailboxName: "Secret", pageSize: 50);
            otherMailbox.RowCount.Should().Be(0);

            var otherFolder = await world.MessagesControllerFor(alice).GetSummaries(null, folderName: "Archive", pageSize: 50);
            otherFolder.RowCount.Should().Be(0);
        }

        [Fact]
        public async Task GetNewSummaries_IsScoped()
        {
            await Seed();
            var result = await world.MessagesControllerFor(bob).GetNewSummaries(null);
            result.Select(r => r.Subject).Should().BeEquivalentTo("for-bob", "for-both");
        }

        [Fact]
        public async Task UserWithoutRules_DisabledUser_AndAnonymous_SeeNothing()
        {
            await Seed();
            var noRules = world.CreateUser("norules");
            var disabled = world.CreateUser("disabled", enabled: false, rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));

            foreach (var user in new[] { noRules, disabled, null })
            {
                (await world.MessagesControllerFor(user).GetSummaries(null, pageSize: 50)).RowCount.Should().Be(0);
                (await world.MailboxesControllerFor(user).GetAll()).Value.Should().BeEmpty();
                await AssertNotFound(() => world.MessagesControllerFor(user).GetMessage(toAlice), toAlice);
            }
        }

        [Fact]
        public async Task RuleChange_TakesEffectOnNextRequest()
        {
            await Seed();
            await AssertNotFound(() => world.MessagesControllerFor(alice).GetMessage(secret), secret);

            world.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "carol@example.com");
            (await world.MessagesControllerFor(alice).GetMessage(secret)).Subject.Should().Be("for-carol");

            world.SetEnabled(alice.Id, false);
            await AssertNotFound(() => world.MessagesControllerFor(alice).GetMessage(secret), secret);
        }

        // --- Dostęp po ID: każdy endpoint, cudza wiadomość = nieistniejąca ---

        public static IEnumerable<object[]> ReadEndpoints() => new[]
        {
            new object[] { "GetMessage" }, new object[] { "Raw" }, new object[] { "Source" }, new object[] { "Download" },
            new object[] { "PlainText" }, new object[] { "Html" }, new object[] { "PartContent" }, new object[] { "PartSource" },
            new object[] { "PartRaw" },
        };

        private static async Task<object> Call(MessagesController c, string endpoint, Guid id, string partId) => endpoint switch
        {
            "GetMessage" => await c.GetMessage(id),
            "Raw" => await c.GetMessageSourceRaw(id),
            "Source" => await c.GetMessageSource(id),
            "Download" => await c.DownloadMessage(id),
            "PlainText" => await c.GetMessagePlainText(id),
            "Html" => await c.GetMessageHtml(id),
            "PartContent" => await c.GetPartContent(id, partId, true),
            "PartSource" => await c.GetPartSource(id, partId),
            "PartRaw" => await c.GetPartSourceRaw(id, partId),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

        private async Task<string> AttachmentPartId(Guid id)
        {
            var message = await world.MessagesControllerFor(admin).GetMessage(id);
            return message.Parts.Flatten(p => p.ChildParts).Single(p => p.Name.StartsWith("secret.txt")).Id;
        }

        private static async Task AssertNotFound(Func<Task> call, Guid id)
        {
            var ex = await Assert.ThrowsAsync<FileNotFoundException>(call);
            ex.Message.Should().Be($"Message with id {id} was not found.");
        }

        [Theory]
        [MemberData(nameof(ReadEndpoints))]
        public async Task ReadById_OtherUsersMessage_IsIndistinguishableFromMissing(string endpoint)
        {
            await Seed();
            string bobsPart = await AttachmentPartId(toBob);
            Guid missing = Guid.NewGuid();

            await AssertNotFound(() => Call(world.MessagesControllerFor(alice), endpoint, toBob, bobsPart), toBob);
            await AssertNotFound(() => Call(world.MessagesControllerFor(alice), endpoint, missing, bobsPart), missing);
            await AssertNotFound(() => Call(world.MessagesControllerFor(alice), endpoint, secret, bobsPart), secret);

            // Ta sama część (ID części) podana przy własnej wiadomości nie daje treści cudzego załącznika.
            string alicesPart = await AttachmentPartId(toAlice);
            alicesPart.Should().Be(bobsPart, "ID części są pozycyjne, więc zgadnięcie ID części nic nie daje bez dostępu do wiadomości");
            var own = await world.MessagesControllerFor(alice).GetPartSource(toAlice, alicesPart);
            own.Should().Contain("SECRET-for-alice").And.NotContain("for-bob");
        }

        [Theory]
        [MemberData(nameof(ReadEndpoints))]
        public async Task ReadById_OwnMessage_Works(string endpoint)
        {
            await Seed();
            string part = await AttachmentPartId(toBob);
            object result = await Call(world.MessagesControllerFor(bob), endpoint, toBob, part);
            result.Should().NotBeNull();
        }

        [Fact]
        public async Task Html_RewritesCidOnlyForOwnMessage()
        {
            await Seed();
            var html = await world.MessagesControllerFor(alice).GetMessageHtml(toAlice);
            // Etap 10c: obraz cid: jest osadzany jako data: (ramka z sandbox nie wysyła ciasteczka sesji).
            html.Value.Should().Contain("<img src=\"data:image/png;base64,");
        }

        [Fact]
        public async Task RawDownload_OfOwnMessage_ContainsOnlyOwnData()
        {
            await Seed();
            var file = await world.MessagesControllerFor(alice).DownloadMessage(toAlice);
            using var reader = new StreamReader(file.FileStream);
            string eml = await reader.ReadToEndAsync();
            eml.Should().Contain("for-alice").And.NotContain("for-bob");
        }

        // --- Zmiany w zakresie (decyzja właściciela nr 1) ---

        [Fact]
        public async Task MarkRead_OtherUsersMessage_Is404_AndDoesNotChangeIt()
        {
            await Seed();
            await AssertNotFound(() => world.MessagesControllerFor(alice).MarkMessageRead(toBob), toBob);
            world.Find(toBob).IsUnread.Should().BeTrue();

            (await world.MessagesControllerFor(alice).MarkMessageRead(toAlice)).Should().BeOfType<OkResult>();
            world.IsUnreadFor(toAlice, alice).Should().BeFalse();
        }

        [Fact]
        public async Task Delete_OtherUsersMessage_Is404_AndDoesNotDeleteIt()
        {
            await Seed();
            await AssertNotFound(() => world.MessagesControllerFor(alice).Delete(toBob), toBob);
            await AssertNotFound(() => world.MessagesControllerFor(alice).Delete(secret), secret);
            world.Find(toBob).Should().NotBeNull();
            world.Find(secret).Should().NotBeNull();

            (await world.MessagesControllerFor(alice).Delete(toAlice)).Should().BeOfType<OkResult>();
            world.Find(toAlice).Should().BeNull();
        }

        [Fact]
        public async Task MarkAllRead_And_DeleteAll_TouchOnlyScope()
        {
            await Seed();
            await world.MessagesControllerFor(alice).MarkAllRead("Default");
            world.IsUnreadFor(toAlice, alice).Should().BeFalse();
            world.IsUnreadFor(toBoth, alice).Should().BeFalse();
            world.IsUnreadFor(toBoth, bob).Should().BeTrue("stan przeczytania jest indywidualny (ADR-058)");
            world.Find(toBob).IsUnread.Should().BeTrue();
            world.Find(bobArchived).IsUnread.Should().BeTrue();

            await world.MessagesControllerFor(alice).DeleteAll("Default");
            world.Find(toAlice).Should().BeNull();
            world.Find(toBoth).Should().BeNull();
            world.Find(toBob).Should().NotBeNull();
            world.Find(bobArchived).Should().NotBeNull();

            await world.MessagesControllerFor(alice).DeleteAll("Secret");
            world.Find(secret).Should().NotBeNull();
        }

        // --- Mailboxy i foldery ---

        [Fact]
        public async Task Mailboxes_UserSeesOnlyMailboxesWithMessagesInScope()
        {
            await Seed();
            (await world.MailboxesControllerFor(alice).GetAll()).Value.Select(m => m.Name).Should().Equal("Default");
            (await world.MailboxesControllerFor(admin).GetAll()).Value.Select(m => m.Name).Should().BeEquivalentTo("Default", "Secret");
        }

        [Fact]
        public async Task Folders_UserSeesOnlyFoldersWithMessagesInScope()
        {
            await Seed();
            (await world.MessagesControllerFor(alice).GetFolders("Default")).Should().Equal("INBOX");
            (await world.MessagesControllerFor(bob).GetFolders("Default")).Should().Equal("INBOX", "Archive");
            (await world.MessagesControllerFor(alice).GetFolders("Secret")).Should().BeEmpty();
            (await world.MessagesControllerFor(admin).GetFolders("Secret")).Should().Equal("INBOX");
            (await world.MessagesControllerFor(admin).GetFolders("Default")).Should().Equal("INBOX", "Archive");
        }
    }
}
