using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Imap;
using Huherko.FakeSmtp.Server.MailAccess;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 8 (ADR-025): IMAP z kontami z bazy i ACL, prawdziwy klient IMAP (MailKit) przeciw serwerowi IMAP
    /// uruchomionemu w procesie testu. Dwóch użytkowników z różnymi regułami, administrator, uprawnienia
    /// oznaczania i usuwania, operacje modyfikujące, zmiany konta w trakcie sesji, powiadomienia po usunięciu.
    /// </summary>
    public class ImapAclTests : IDisposable
    {
        private const string AlicePassword = "Imap-Pass-Zielony-2026";
        private const string BobPassword = "Imap-Pass-Niebieski-2026";
        private const string AdminPassword = "Imap-Pass-Czerwony-2026";

        private readonly ImapAclHarness harness;
        private readonly AppUser alice;
        private readonly AppUser bob;
        private readonly AppUser admin;

        public ImapAclTests() : this(null)
        {
        }

        private ImapAclTests(Action<ServerOptions> configure)
        {
            harness = new ImapAclHarness(configure);
            alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = harness.World.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = harness.World.CreateUser("admin", Role.AdministratorId);
            harness.World.SetPassword(alice.Id, AlicePassword);
            harness.World.SetPassword(bob.Id, BobPassword);
            harness.World.SetPassword(admin.Id, AdminPassword);
        }

        public void Dispose() => harness.Dispose();

        private AclWorld World => harness.World;

        private void SetPermissions(AppUser user, bool markRead, bool delete) =>
            World.UpdateUser(user.Id, u =>
            {
                u.CanMarkMessagesRead = markRead;
                u.CanDeleteMessages = delete;
            });

        /// <summary>Widok alice/bob/admin: wiadomości w różnych mailboxach i folderach, jedna wspólna.</summary>
        private async Task<Dictionary<string, Guid>> SeedMessages()
        {
            return new Dictionary<string, Guid>
            {
                ["for-alice"] = await World.AddMessage("for-alice", new[] { "alice@example.com" }),
                ["for-bob"] = await World.AddMessage("for-bob", new[] { "bob@example.com" }),
                ["for-both"] = await World.AddMessage("for-both", new[] { "alice@example.com", "bob@example.com" }),
                ["alice-other-mailbox"] = await World.AddMessage("alice-other-mailbox", new[] { "alice@example.com" }, "Other", "Archive"),
                ["for-nobody"] = await World.AddMessage("for-nobody", new[] { "carol@example.com" }),
            };
        }

        private static string[] Subjects(IMailFolder folder, IList<UniqueId> uids) =>
            uids.Count == 0
                ? Array.Empty<string>()
                : folder.Fetch(uids, MessageSummaryItems.Envelope).Select(m => m.Envelope.Subject).OrderBy(s => s).ToArray();

        private static string[] AllSubjects(IMailFolder folder) => Subjects(folder, folder.Search(SearchQuery.All));

        // ---------------- logowanie ----------------

        [Fact]
        public void Login_DatabaseAccountWithCorrectPassword_Succeeds()
        {
            using var client = harness.Login("alice", AlicePassword);
            client.IsAuthenticated.Should().BeTrue();
        }

        [Theory]
        [InlineData("alice", "zle-haslo")]
        [InlineData("nobody", "Imap-Pass-Zielony-2026")]
        [InlineData("", "")]
        public void Login_WrongPasswordOrUnknownAccount_Fails(string user, string password)
        {
            using var client = harness.Connect();
            Action login = () => client.Authenticate(user, password);
            login.Should().Throw<AuthenticationException>();
        }

        [Fact]
        public void Login_UserNameIsCaseInsensitive_LikeWeb()
        {
            using var client = harness.Login("ALICE", AlicePassword);
            client.IsAuthenticated.Should().BeTrue();
        }

        [Fact]
        public void Login_DisabledAccount_Fails()
        {
            World.SetEnabled(alice.Id, false);
            using var client = harness.Connect();
            Action login = () => client.Authenticate("alice", AlicePassword);
            login.Should().Throw<AuthenticationException>();
        }

        [Fact]
        public void Login_AccountWithForcedPasswordChange_Fails()
        {
            World.UpdateUser(alice.Id, u => u.MustChangePassword = true);
            using var client = harness.Connect();
            Action login = () => client.Authenticate("alice", AlicePassword);
            login.Should().Throw<AuthenticationException>();
        }

        [Fact]
        public void Login_AfterFiveFailedAttempts_AccountIsLockedOutForCorrectPasswordToo()
        {
            for (int i = 0; i < 5; i++)
            {
                using var bad = harness.Connect();
                Action wrong = () => bad.Authenticate("alice", "zle-haslo-" + i);
                wrong.Should().Throw<AuthenticationException>();
            }

            using var client = harness.Connect();
            Action login = () => client.Authenticate("alice", AlicePassword);
            login.Should().Throw<AuthenticationException>();

            // Blokada jest wspólna z Web (ta sama tabela kont).
            using var context = World.NewContext();
            context.AppUsers.Single(u => u.Id == alice.Id).LockoutEnd.Should().BeAfter(DateTime.UtcNow);
        }

        [Fact]
        public void Login_PasswordIsStoredOnlyAsHash_LegacyConfigUsersAreNotAccepted()
        {
            harness.Options.Users = new[] { new UserOptions { Username = "legacy", Password = "legacy-plain", DefaultMailbox = "Default" } };
            harness.Options.AuthenticationRequired = false;

            using var client = harness.Connect();
            Action login = () => client.Authenticate("legacy", "legacy-plain");
            login.Should().Throw<AuthenticationException>("anonimowy IMAP jest domyślnie wyłączony, a hasła z konfiguracji nie dotyczą IMAP");
        }

        [Fact]
        public void Commands_WithoutLogin_AreRejected()
        {
            using var client = harness.Connect();
            Action open = () => client.Inbox.Open(FolderAccess.ReadOnly);
            open.Should().Throw<Exception>();
        }

        // ---------------- zakres: LIST / SELECT / SEARCH / FETCH / STATUS ----------------

        [Fact]
        public async Task TwoUsers_SeeOnlyMessagesInTheirScope_InVirtualInbox()
        {
            await SeedMessages();

            using var aliceClient = harness.Login("alice", AlicePassword);
            aliceClient.Inbox.Open(FolderAccess.ReadOnly);
            AllSubjects(aliceClient.Inbox).Should().Equal("alice-other-mailbox", "for-alice", "for-both");
            aliceClient.Inbox.Count.Should().Be(3);

            using var bobClient = harness.Login("bob", BobPassword);
            bobClient.Inbox.Open(FolderAccess.ReadOnly);
            AllSubjects(bobClient.Inbox).Should().Equal("for-bob", "for-both");
            bobClient.Inbox.Count.Should().Be(2);
        }

        [Fact]
        public async Task List_ForUser_ShowsOwnFolders_AndMailboxFoldersDoNotExist()
        {
            await SeedMessages();

            using var client = harness.Login("alice", AlicePassword);
            var folders = client.GetFolders(new FolderNamespace('/', "")).Select(f => f.FullName).ToArray();
            folders.Should().BeEquivalentTo(new[] { "INBOX", "Drafts", "Sent Items", "Deleted Items", "Junk Email", "Archive" });

            Action select = () => client.GetFolder("Projects").Open(FolderAccess.ReadOnly);
            select.Should().Throw<Exception>("folder mailboxa nie istnieje w widoku User");
        }

        [Fact]
        public async Task List_ForUser_MarksSystemFoldersWithSpecialUseAttributes()
        {
            await SeedMessages();

            using var raw = harness.Raw();
            raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
            string list = string.Join("\n", raw.Send("a2 LIST \"\" \"*\""));
            list.Should().Contain("\\Sent").And.Contain("\\Trash").And.Contain("\\Junk").And.Contain("\\Drafts").And.Contain("\\Archive");
        }

        [Fact]
        public async Task Search_ByCriteria_IsLimitedToScope()
        {
            await SeedMessages();

            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadOnly);
            client.Inbox.Search(SearchQuery.SubjectContains("for-bob")).Should().BeEmpty();
            client.Inbox.Search(SearchQuery.SubjectContains("for-nobody")).Should().BeEmpty();
            Subjects(client.Inbox, client.Inbox.Search(SearchQuery.SubjectContains("for-"))).Should().Equal("for-alice", "for-both");
            client.Inbox.Search(SearchQuery.NotSeen).Count.Should().Be(3);
        }

        [Fact]
        public async Task Status_CountsOnlyScope()
        {
            await SeedMessages();

            using var client = harness.Login("bob", BobPassword);
            client.Inbox.Status(StatusItems.Count | StatusItems.Unread);
            client.Inbox.Count.Should().Be(2);
            client.Inbox.Unread.Should().Be(2);
        }

        [Fact]
        public async Task Fetch_ByUidOfForeignMessage_ReturnsNoData()
        {
            var ids = await SeedMessages();
            uint bobUid = (uint)World.Find(ids["for-bob"]).ImapUid;

            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadOnly);
            client.Inbox.Fetch(new[] { new UniqueId(bobUid) }, MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure)
                .Should().BeEmpty();
            Action get = () => client.Inbox.GetMessage(new UniqueId(bobUid));
            get.Should().Throw<MessageNotFoundException>();
        }

        [Fact]
        public async Task Fetch_OwnMessage_ReturnsFullContent()
        {
            var ids = await SeedMessages();
            uint uid = (uint)World.Find(ids["alice-other-mailbox"]).ImapUid;

            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadOnly);
            var message = client.Inbox.GetMessage(new UniqueId(uid));
            message.Subject.Should().Be("alice-other-mailbox");
            message.TextBody.Should().Contain("Body of alice-other-mailbox");
        }

        [Fact]
        public async Task UserWithoutRules_SeesEmptyInbox()
        {
            await SeedMessages();
            var carol = World.CreateUser("carol");
            World.SetPassword(carol.Id, "Imap-Pass-Zolty-2026");

            using var client = harness.Login("carol", "Imap-Pass-Zolty-2026");
            client.Inbox.Open(FolderAccess.ReadOnly);
            client.Inbox.Count.Should().Be(0);
            client.Inbox.Search(SearchQuery.All).Should().BeEmpty();
        }

        // ---------------- uprawnienia: STORE \Seen, \Deleted, EXPUNGE ----------------

        [Fact]
        public async Task UserWithoutMarkReadPermission_CannotMarkRead_ButCanFlagInOwnView()
        {
            var ids = await SeedMessages();
            SetPermissions(alice, markRead: false, delete: false);
            uint uid = (uint)World.Find(ids["for-alice"]).ImapUid;

            using (var client = harness.Login("alice", AlicePassword))
            {
                client.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite);
                client.Inbox.PermanentFlags.Should().NotHaveFlag(MessageFlags.Seen);
                client.Inbox.PermanentFlags.Should().HaveFlag(MessageFlags.Deleted).And.HaveFlag(MessageFlags.Flagged);
            }

            using var raw = harness.Raw();
            raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
            raw.Command("a2 SELECT INBOX").Should().StartWith("a2 OK [READ-WRITE]");
            raw.Command($"a3 UID STORE {uid} +FLAGS (\\Seen)").Should().StartWith("a3 NO [NOPERM]");
            raw.Command($"a4 UID STORE {uid} +FLAGS.SILENT (\\Flagged)").Should().StartWith("a4 OK");

            // Niejawne \Seen przy FETCH BODY[] (bez PEEK) też nie zmienia stanu.
            string.Join("\n", raw.Send($"a7 UID FETCH {uid} (BODY[])")).Should().Contain("for-alice").And.Contain("a7 OK");

            World.IsUnreadFor(ids["for-alice"], alice).Should().BeTrue();
            using var context = World.NewContext();
            context.UserMessageStates.Single(s => s.UserId == alice.Id && s.MessageId == ids["for-alice"]).IsImportant.Should().BeTrue();
        }

        [Fact]
        public async Task UserWithMarkReadPermission_MarksOnlyOwnMessagesRead()
        {
            var ids = await SeedMessages();
            SetPermissions(alice, markRead: true, delete: false);
            uint uid = (uint)World.Find(ids["for-alice"]).ImapUid;

            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite);
            client.Inbox.PermanentFlags.Should().HaveFlag(MessageFlags.Seen);
            client.Inbox.AddFlags(new UniqueId(uid), MessageFlags.Seen, true);

            World.IsUnreadFor(ids["for-alice"], alice).Should().BeFalse();
            World.Find(ids["for-bob"]).IsUnread.Should().BeTrue();

            using var raw = harness.Raw();
            raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
            raw.Command("a2 SELECT INBOX").Should().StartWith("a2 OK [READ-WRITE]");
            raw.Command($"a3 UID STORE {uid} +FLAGS (\\Deleted)").Should().StartWith("a3 OK");
            World.Find(ids["for-alice"]).Should().NotBeNull("\\Deleted dotyczy tylko widoku użytkownika, nie fizycznego obiektu");
        }

        [Fact]
        public async Task DeletedFlag_OverImap_RemovesMessageOnlyFromTheUsersView()
        {
            var ids = await SeedMessages();
            SetPermissions(alice, markRead: false, delete: false);
            uint uid = (uint)World.Find(ids["for-both"]).ImapUid;

            using (var client = harness.Login("alice", AlicePassword))
            {
                client.Inbox.Open(FolderAccess.ReadWrite);
                client.Inbox.AddFlags(new UniqueId(uid), MessageFlags.Deleted, true);
                client.Inbox.Expunge();
                client.Inbox.Count.Should().Be(2);
                AllSubjects(client.Inbox).Should().Equal("alice-other-mailbox", "for-alice");

                var trash = client.GetFolder("Deleted Items");
                trash.Open(FolderAccess.ReadWrite);
                AllSubjects(trash).Should().Equal("for-both");

                // Drugie usunięcie (z Elementów usuniętych) zabiera wiadomość z widoku alice.
                trash.AddFlags(new UniqueId(uid), MessageFlags.Deleted, true);
                trash.Expunge();
                trash.Count.Should().Be(0);
            }

            World.Find(ids["for-both"]).Should().NotBeNull("fizyczna wiadomość zostaje");
            using var bobClient = harness.Login("bob", BobPassword);
            bobClient.Inbox.Open(FolderAccess.ReadOnly);
            AllSubjects(bobClient.Inbox).Should().Equal("for-bob", "for-both");
        }

        [Fact]
        public async Task DeletingLastVisibleMessageOverImap_NotifiesUserWhoLostIt()
        {
            // Znane ograniczenie z etapu 6: IMAP powiadamiał po mailboxie PO zmianie, więc bob (bez innych wiadomości
            // w mailboxie) nie dostawał zdarzenia. Teraz administrator usuwa folder, a odbiorcy liczeni są przed usunięciem.
            await World.AddMessage("bob-only", new[] { "bob@example.com" }, "Default", "Projects");
            harness.Connected.Add("c-bob", bob.Id);
            harness.Connected.Add("c-alice", alice.Id);

            using var client = harness.Login("admin", AdminPassword);
            var root = client.GetFolder(new FolderNamespace('/', ""));
            root.GetSubfolder("Projects").Delete();

            harness.Recipients("messageschanged").Should().Contain(bob.Id.ToString()).And.NotContain(alice.Id.ToString());
            harness.Recipients("folderschanged").Should().Contain(bob.Id.ToString());
        }

        [Fact]
        public async Task StoreSeen_WithPermissions_SendsEventOnlyToUsersWhoSeeTheMessage()
        {
            var ids = await SeedMessages();
            harness.Connected.Add("c-alice", alice.Id);
            harness.Connected.Add("c-bob", bob.Id);
            uint uid = (uint)World.Find(ids["for-alice"]).ImapUid;

            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadWrite);
            client.Inbox.AddFlags(new UniqueId(uid), MessageFlags.Seen, true);

            harness.Recipients("messageschanged").Should().Equal(alice.Id.ToString());
        }

        // ---------------- operacje modyfikujące: tylko administrator ----------------

        [Fact]
        public async Task User_ManagesOwnFolders_AndCopies_ButCannotAppend()
        {
            var ids = await SeedMessages();
            uint uid = (uint)World.Find(ids["for-alice"]).ImapUid;
            int before = World.NewContext().Messages.Count();

            using var client = harness.Login("alice", AlicePassword);
            var root = client.GetFolder(new FolderNamespace('/', ""));

            Action append = () => client.Inbox.Append(new MimeMessage(new[] { MailboxAddress.Parse("x@example.com") },
                new[] { MailboxAddress.Parse("alice@example.com") }, "appended", new TextPart("plain") { Text = "x" }));
            append.Should().Throw<ImapCommandException>();

            using (var raw = harness.Raw())
            {
                raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
                raw.Command("a2 CREATE Mine/Sub").Should().StartWith("a2 OK");
                raw.Command("a3 RENAME Mine/Sub Mine/Renamed").Should().StartWith("a3 OK");
                raw.Command("a4 DELETE Archive").Should().StartWith("a4 NO");
                raw.Command("a5 CREATE Mine").Should().StartWith("a5 NO");
                raw.Command("a6 CREATE Inbox").Should().StartWith("a6 NO");
            }

            client.GetFolders(new FolderNamespace('/', "")).Select(f => f.FullName).Should().Contain("Mine/Renamed");

            client.Inbox.Open(FolderAccess.ReadWrite);
            client.Inbox.CopyTo(new UniqueId(uid), client.GetFolder("Mine/Renamed"));
            var mine = client.GetFolder("Mine/Renamed");
            mine.Open(FolderAccess.ReadOnly);
            AllSubjects(mine).Should().Equal("for-alice");
            mine.Close();
            client.Inbox.Open(FolderAccess.ReadOnly);
            AllSubjects(client.Inbox).Should().Contain("for-alice", "kopia dodaje drugie umieszczenie, nie przenosi");
            client.Inbox.Close();

            using (var raw = harness.Raw())
            {
                raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
                raw.Command("a2 DELETE Mine").Should().StartWith("a2 NO");
                raw.Command("a3 DELETE Mine/Renamed").Should().StartWith("a3 OK");
            }

            using var context = World.NewContext();
            context.Messages.Count().Should().Be(before, "COPY i foldery nie tworzą fizycznych wiadomości");
            context.MailboxFolders.Any(f => f.Name == "Mine").Should().BeFalse("foldery użytkownika nie są folderami mailboxa");
        }

        [Fact]
        public void RejectedAppend_DoesNotHangTheSession()
        {
            // Poprawka w LumiSoft: po odrzuceniu APPEND (NO/BAD) serwer nie czytał już kolejnych poleceń.
            using var raw = harness.Raw();
            raw.Command($"a1 LOGIN alice {AlicePassword}").Should().StartWith("a1 OK");
            raw.Command("a2 APPEND INBOX {5}").Should().StartWith("a2 NO [NOPERM]");
            raw.Command("a3 NOOP").Should().StartWith("a3 OK");
        }

        // ---------------- administrator: zachowanie jak w upstream ----------------

        [Fact]
        public async Task Administrator_SeesMailboxFoldersAndAllMessagesOfDefaultMailbox()
        {
            await SeedMessages();

            using var client = harness.Login("admin", AdminPassword);
            client.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite);
            AllSubjects(client.Inbox).Should().Equal("for-alice", "for-bob", "for-both", "for-nobody");

            var root = client.GetFolder(new FolderNamespace('/', ""));
            var created = root.Create("AdminFolder", true);
            created.Should().NotBeNull();
            World.NewContext().MailboxFolders.Any(f => f.Name == "AdminFolder").Should().BeTrue();
        }

        [Fact]
        public async Task Administrator_ConfiguredDefaultMailbox_IsUsedForImapView()
        {
            await SeedMessages();
            harness.Options.Users = new[] { new UserOptions { Username = "admin", Password = "ignored", DefaultMailbox = "Other" } };

            using var client = harness.Login("admin", AdminPassword);
            var folders = client.GetFolders(new FolderNamespace('/', "")).Select(f => f.FullName).ToArray();
            folders.Should().Contain("Archive");
        }

        // ---------------- zmiany konta w trakcie sesji ----------------

        [Fact]
        public async Task DisablingAccountDuringSession_HidesEverythingFromNextCommand()
        {
            await SeedMessages();
            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadOnly);
            client.Inbox.Search(SearchQuery.All).Count.Should().Be(3);

            World.SetEnabled(alice.Id, false);

            client.Inbox.Search(SearchQuery.All).Should().BeEmpty();
            client.GetFolders(new FolderNamespace('/', "")).Should().BeEmpty();
        }

        [Fact]
        public async Task PasswordChangeDuringSession_InvalidatesSession()
        {
            await SeedMessages();
            using var client = harness.Login("alice", AlicePassword);
            client.Inbox.Open(FolderAccess.ReadOnly);

            World.SetPassword(alice.Id, "Imap-Pass-Nowe-Haslo-2026");

            client.Inbox.Search(SearchQuery.All).Should().BeEmpty();
        }

        [Fact]
        public async Task RuleChange_ChangesUidValidityOfVirtualInbox()
        {
            await SeedMessages();
            uint before;
            using (var client = harness.Login("alice", AlicePassword))
            {
                client.Inbox.Open(FolderAccess.ReadOnly);
                before = client.Inbox.UidValidity;
                client.Inbox.Count.Should().Be(3);
            }

            World.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "carol@example.com");

            uint after;
            using (var client = harness.Login("alice", AlicePassword))
            {
                client.Inbox.Open(FolderAccess.ReadOnly);
                after = client.Inbox.UidValidity;
                after.Should().NotBe(before);
                client.Inbox.Count.Should().Be(4);
            }

            using (var client = harness.Login("alice", AlicePassword))
            {
                client.Inbox.Open(FolderAccess.ReadOnly);
                client.Inbox.UidValidity.Should().Be(after, "te same reguły dają stałą wartość");
            }
        }
    }

    /// <summary>Etap 8: anonimowy IMAP po jawnym włączeniu <see cref="ServerOptions.ImapAllowAnonymous"/>.</summary>
    public class ImapAnonymousAccessTests : IDisposable
    {
        private readonly ImapAclHarness harness = new ImapAclHarness(o => o.ImapAllowAnonymous = true);

        public void Dispose() => harness.Dispose();

        [Fact]
        public async Task AnonymousEnabled_UnknownLogin_GetsReadOnlyDefaultMailbox()
        {
            Guid id = await harness.World.AddMessage("in-default", new[] { "x@example.com" });
            await harness.World.AddMessage("in-other", new[] { "x@example.com" }, "Other");
            uint uid = (uint)harness.World.Find(id).ImapUid;

            using var client = harness.Login("whoever", "anything");
            client.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadOnly);
            client.Inbox.Search(SearchQuery.All).Count.Should().Be(1);

            using (var raw = harness.Raw())
            {
                raw.Command("a1 LOGIN whoever anything").Should().StartWith("a1 OK");
                raw.Command("a2 SELECT INBOX").Should().StartWith("a2 OK");
                raw.Command($"a3 UID STORE {uid} +FLAGS (\\Seen)").Should().StartWith("a3 NO [NOPERM]");
            }

            Action create = () => client.GetFolder(new FolderNamespace('/', "")).Create("X", true);
            create.Should().Throw<ImapCommandException>();
            harness.World.Find(id).IsUnread.Should().BeTrue();
        }

        [Fact]
        public void AnonymousEnabled_WrongPasswordOfExistingAccount_StillFails()
        {
            var alice = harness.World.CreateUser("alice");
            harness.World.SetPassword(alice.Id, "Imap-Pass-Zielony-2026");

            using var client = harness.Connect();
            Action login = () => client.Authenticate("alice", "zle-haslo");
            login.Should().Throw<AuthenticationException>();
        }
    }

    /// <summary>Etap 8: UIDVALIDITY wirtualnego INBOX jest stabilne dla tych samych reguł i różne dla innych.</summary>
    public class ImapViewUidValidityTests
    {
        [Fact]
        public async System.Threading.Tasks.Task SameRules_SameValue_DifferentRules_DifferentValue()
        {
            using var world = new AclWorld();
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            var access = new Huherko.FakeSmtp.Server.Acl.MessageAccessService(world.NewContext());

            int Value() => MailAccessResolver.ResolveAsync(world.NewContext(), access, null, new ServerOptions()).Result.GetUidValidity("INBOX");
            Value().Should().Be(1234, "sesja bez logowania ma widok None ze stałą wartością");

            var principal1 = await access.GetPrincipalAsync(alice.Id);
            var principal2 = await access.GetPrincipalAsync(alice.Id);
            world.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "carol@example.com");
            var principal3 = await access.GetPrincipalAsync(alice.Id);

            int V(Huherko.FakeSmtp.Server.Acl.AccessPrincipal p) =>
                new MailView(MailViewKind.User, p, null, false, false, access).GetUidValidity("INBOX");

            V(principal1).Should().Be(V(principal2)).And.BePositive();
            V(principal3).Should().NotBe(V(principal1));
        }
    }
}
