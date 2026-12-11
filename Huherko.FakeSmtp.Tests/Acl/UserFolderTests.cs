using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-058: foldery, przenoszenie, kopiowanie i indywidualne usuwanie; test izolacji użytkowników A i B.</summary>
    public class UserFolderTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;
        private Guid shared;
        private Guid other;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            shared = await world.AddMessage("shared", new[] { "team@example.com" });
            other = await world.AddMessage("other", new[] { "team@example.com" });
        }

        private async Task<Guid> CreateFolder(AppUser user, string name, Guid? parent = null)
        {
            var result = await world.MailFoldersControllerFor(user).Create(new MailFoldersController.FolderRequest { Name = name, ParentId = parent });
            return result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<UserFolderView>().Which.Id;
        }

        private async Task<Guid> SystemFolder(AppUser user, string kind) =>
            (await world.MailFoldersControllerFor(user).List()).Single(f => f.Kind == kind).Id;

        [Fact]
        public async Task NewUser_GetsSystemFolders_InExchangeOrder()
        {
            await Seed();
            var folders = await world.MailFoldersControllerFor(alice).List();
            folders.Select(f => f.Path).Should().Equal("Inbox", "Drafts", "Sent Items", "Deleted Items", "Junk Email", "Archive");
        }

        [Fact]
        public async Task Messages_AreInInbox_ByDefault_ForEveryone()
        {
            await Seed();
            (await world.FoldersOf(shared, alice)).Should().Equal("Inbox");
            (await world.FoldersOf(shared, bob)).Should().Equal("Inbox");
        }

        [Fact]
        public async Task AliceMoves_ReadsAndDeletes_BobKeepsEverything()
        {
            await Seed();
            Guid projects = await CreateFolder(alice, "Projekty");

            // A: oznacza jako przeczytaną, przenosi do własnego folderu.
            await world.MessagesControllerFor(alice, userFolders: true).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { shared } });
            var moved = await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = projects });
            moved.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkMailResult>().Which.Updated.Should().Equal(shared);

            (await world.FoldersOf(shared, alice)).Should().Equal("Projekty");
            (await world.FoldersOf(shared, bob)).Should().Equal(new[] { "Inbox" }, "B nadal widzi wiadomość w swojej skrzynce odbiorczej");
            world.IsUnreadFor(shared, alice).Should().BeFalse();
            world.IsUnreadFor(shared, bob).Should().BeTrue("B zachowuje własny stan przeczytania");

            // A: usuwa ze swojej skrzynki (pierwsze usunięcie = Elementy usunięte, drugie = znika z widoku A).
            await world.MessagesControllerFor(alice, userFolders: true).BulkTrash(new BulkMessageRequest { Ids = new[] { shared } });
            (await world.FoldersOf(shared, alice)).Should().Equal("Deleted Items");
            var second = await world.MessagesControllerFor(alice, userFolders: true).BulkTrash(new BulkMessageRequest { Ids = new[] { shared } });
            second.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkMailResult>().Which.Removed.Should().Equal(shared);
            (await world.FoldersOf(shared, alice)).Should().BeEmpty("A nie ma już dostępu w swoim widoku");

            // B: dalej widzi wiadomość, nie traci dostępu, wiadomość fizycznie istnieje.
            (await world.FoldersOf(shared, bob)).Should().Equal("Inbox");
            world.Find(shared).Should().NotBeNull();
            await world.MessagesControllerFor(bob, userFolders: true).Awaiting(c => c.GetMessage(shared)).Should().NotThrowAsync();
            await world.MessagesControllerFor(alice, userFolders: true).Awaiting(c => c.GetMessage(shared)).Should().ThrowAsync<System.IO.FileNotFoundException>();
            (await world.FoldersOf(other, alice)).Should().Equal(new[] { "Inbox" }, "pozostałe wiadomości A są nietknięte");
        }

        [Fact]
        public async Task Copy_AddsSecondFolder_WithoutPhysicalCopy_AndMovePlacesOnlyInTarget()
        {
            await Seed();
            Guid projects = await CreateFolder(alice, "Projekty");
            Guid archive = await SystemFolder(alice, "Archive");

            await world.MessagesControllerFor(alice, userFolders: true).BulkCopy(new BulkMoveRequest { Ids = new[] { shared }, FolderId = projects });
            (await world.FoldersOf(shared, alice)).Should().BeEquivalentTo(new[] { "Inbox", "Projekty" });

            await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = archive });
            (await world.FoldersOf(shared, alice)).Should().Equal("Archive");

            using var context = world.NewContext();
            context.Messages.Count(m => m.Id == shared).Should().Be(1, "nie powstają fizyczne kopie");
        }

        [Fact]
        public async Task Move_OfMessageOutsideScope_IsNotFound_AndNotChanged()
        {
            await Seed();
            var carol = world.CreateUser("carol", rules: (AccessRuleType.RECIPIENT_EMAIL, "carol@example.com"));
            Guid folder = await CreateFolder(carol, "Moje");

            var result = await world.MessagesControllerFor(carol, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = folder });

            result.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkMailResult>().Which.NotFound.Should().Equal(shared);
            using var context = world.NewContext();
            context.UserMessageFolders.Should().BeEmpty();
        }

        [Fact]
        public async Task Move_ToAnotherUsersFolder_IsRejected()
        {
            await Seed();
            Guid bobs = await CreateFolder(bob, "Prywatne");

            var result = await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = bobs });

            result.Result.Should().BeOfType<NotFoundObjectResult>();
            (await world.FoldersOf(shared, alice)).Should().Equal("Inbox");
        }

        [Fact]
        public async Task Folders_Subfolders_Rename_Delete_AndValidation()
        {
            await Seed();
            var folders = world.MailFoldersControllerFor(alice);
            Guid parent = await CreateFolder(alice, "Projekty");
            Guid child = await CreateFolder(alice, "Alfa", parent);
            (await folders.List()).Select(f => f.Path).Should().Contain("Projekty/Alfa");

            (await folders.Create(new MailFoldersController.FolderRequest { Name = "projekty" })).Should().BeOfType<ConflictObjectResult>();
            (await folders.Create(new MailFoldersController.FolderRequest { Name = "a/b" })).Should().BeOfType<BadRequestObjectResult>();
            (await folders.Create(new MailFoldersController.FolderRequest { Name = " " })).Should().BeOfType<BadRequestObjectResult>();
            (await folders.Update(parent, new MailFoldersController.FolderRequest { Name = "Klienci" })).Should().BeOfType<OkObjectResult>();
            (await folders.List()).Select(f => f.Path).Should().Contain("Klienci/Alfa");
            (await folders.Update(parent, new MailFoldersController.FolderRequest { Name = "Klienci", ParentId = child })).Should().BeOfType<BadRequestObjectResult>("folder nie może trafić do własnego podfolderu");
            (await folders.Update(await SystemFolder(alice, "Inbox"), new MailFoldersController.FolderRequest { Name = "X" })).Should().BeOfType<BadRequestObjectResult>();
            (await folders.Delete(await SystemFolder(alice, "Sent"))).Should().BeOfType<BadRequestObjectResult>();

            await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = child });
            (await folders.Delete(parent)).Should().BeOfType<OkResult>();
            (await folders.List()).Select(f => f.Path).Should().NotContain(p => p.StartsWith("Klienci"));
            (await world.FoldersOf(shared, alice)).Should().Equal(new[] { "Deleted Items" }, "wiadomości z usuniętego folderu trafiają do Elementów usuniętych");
        }

        [Fact]
        public async Task OtherUsersFolder_CannotBeChanged()
        {
            await Seed();
            Guid bobs = await CreateFolder(bob, "Prywatne");

            (await world.MailFoldersControllerFor(alice).Update(bobs, new MailFoldersController.FolderRequest { Name = "Moje" })).Should().BeOfType<NotFoundObjectResult>();
            (await world.MailFoldersControllerFor(alice).Delete(bobs)).Should().BeOfType<NotFoundObjectResult>();
            (await world.MailFoldersControllerFor(bob).List()).Select(f => f.Path).Should().Contain("Prywatne");
        }

        [Fact]
        public async Task Counts_FollowUserFolders()
        {
            await Seed();
            Guid projects = await CreateFolder(alice, "Projekty");
            await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = projects });

            var aliceCounts = (await world.MessagesControllerFor(alice, userFolders: true).GetCounts()).Single();
            aliceCounts.Folders.Single(f => f.Name == "Inbox").Total.Should().Be(1);
            aliceCounts.Folders.Single(f => f.Name == "Projekty").Total.Should().Be(1);
            var bobCounts = (await world.MessagesControllerFor(bob, userFolders: true).GetCounts()).Single();
            bobCounts.Folders.Single(f => f.Name == "Inbox").Total.Should().Be(2);
        }

        [Fact]
        public async Task PhysicalDelete_RemovesFolderPlacementsAndStates()
        {
            await Seed();
            Guid projects = await CreateFolder(alice, "Projekty");
            await world.MessagesControllerFor(alice, userFolders: true).BulkMove(new BulkMoveRequest { Ids = new[] { shared }, FolderId = projects });

            await world.MessagesControllerFor(alice).Delete(shared);

            using var context = world.NewContext();
            context.UserMessageFolders.Should().BeEmpty();
            (await world.FoldersOf(shared, bob)).Should().BeEmpty();
        }
    }
}
