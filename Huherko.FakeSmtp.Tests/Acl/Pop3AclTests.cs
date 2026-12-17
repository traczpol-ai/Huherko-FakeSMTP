using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Net.Pop3;
using MailKit.Security;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 9 (ADR-026): POP3 z kontami z bazy i ACL, prawdziwy klient POP3 (MailKit) i surowa sesja przeciw serwerowi POP3
    /// Huherko FakeSMTP w procesie testu. Logowanie i blokada, dwóch użytkowników z różnymi regułami, administrator, DELE
    /// (domyślnie wyłączone, uprawnienie, QUIT/RSET), zmiany konta i reguł w trakcie sesji, powiadomienia po usunięciu.
    /// </summary>
    public class Pop3AclTests : IDisposable
    {
        internal const string AlicePassword = "Pop3-Haslo-Zielone-2026";
        internal const string BobPassword = "Pop3-Haslo-Niebieskie-2026";
        internal const string AdminPassword = "Pop3-Haslo-Czerwone-2026";

        private readonly Pop3AclHarness harness;
        private readonly AppUser alice;
        private readonly AppUser bob;
        private readonly AppUser admin;

        public Pop3AclTests() : this(null)
        {
        }

        protected Pop3AclTests(Action<ServerOptions> configure)
        {
            harness = new Pop3AclHarness(configure);
            alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = harness.World.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = harness.World.CreateUser("admin", Role.AdministratorId);
            harness.World.SetPassword(alice.Id, AlicePassword);
            harness.World.SetPassword(bob.Id, BobPassword);
            harness.World.SetPassword(admin.Id, AdminPassword);
        }

        public void Dispose() => harness.Dispose();

        private AclWorld World => harness.World;

        private Pop3AclHarness Harness => harness;

        private AppUser Alice => alice;

        private AppUser Bob => bob;

        private void SetPermissions(AppUser user, bool markRead, bool delete) =>
            World.UpdateUser(user.Id, u =>
            {
                u.CanMarkMessagesRead = markRead;
                u.CanDeleteMessages = delete;
            });

        /// <summary>Jak w IMAP: wiadomości w różnych mailboxach i folderach, jedna wspólna, jedna niczyja.</summary>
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

        private static string[] Subjects(Pop3Client client) =>
            Enumerable.Range(0, client.Count).Select(i => client.GetMessage(i).Subject).OrderBy(s => s).ToArray();

        // ---------------- logowanie ----------------

        [Fact]
        public void Login_DatabaseAccountWithCorrectPassword_Succeeds()
        {
            using var client = harness.Login("alice", AlicePassword);
            client.IsAuthenticated.Should().BeTrue();
        }

        [Theory]
        [InlineData("alice", "zle-haslo")]
        [InlineData("nobody", AlicePassword)]
        public void Login_WrongPasswordOrUnknownAccount_Fails(string user, string password)
        {
            using var client = harness.Connect();
            Action login = () => client.Authenticate(user, password);
            login.Should().Throw<AuthenticationException>();
        }

        [Fact]
        public void Login_FailureLooksTheSameForUnknownAndExistingAccount()
        {
            using var session = harness.Raw();
            string unknownUser = session.Command("USER nobody");
            string unknownPass = session.Command("PASS " + AlicePassword);
            string knownUser = session.Command("USER alice");
            string knownPass = session.Command("PASS zle-haslo");

            unknownUser.Should().Be(knownUser);
            unknownPass.Should().Be(knownPass).And.StartWith("-ERR [AUTH]");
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
                using var bad = harness.Raw();
                bad.Login("alice", "zle-haslo-" + i).Should().BeFalse();
            }

            using var client = harness.Connect();
            Action login = () => client.Authenticate("alice", AlicePassword);
            login.Should().Throw<AuthenticationException>();

            // Blokada jest wspólna z Web i IMAP (ta sama tabela kont).
            using var db = World.NewContext();
            db.AppUsers.Single(u => u.Id == alice.Id).LockoutEnd.Should().NotBeNull();
        }

        [Fact]
        public void Login_PasswordFromServerOptionsUsers_IsNotAccepted()
        {
            using var other = new Pop3AclHarness(o => o.Users = new[] { new UserOptions { Username = "legacy", Password = "legacy-password" } });
            using var session = other.Raw();
            session.Login("legacy", "legacy-password").Should().BeFalse();
        }

        [Fact]
        public void Pass_WithoutUser_AndUserAfterLogin_AreRejected()
        {
            using var session = harness.Raw();
            session.Command("PASS " + AlicePassword).Should().StartWith("-ERR");
            session.Login("alice", AlicePassword).Should().BeTrue();
            session.Command("USER bob").Should().StartWith("-ERR");
            session.Command("PASS " + BobPassword).Should().StartWith("-ERR");
        }

        [Fact]
        public void CommandsBeforeLogin_AreRejected()
        {
            using var session = harness.Raw();
            foreach (string command in new[] { "STAT", "LIST", "UIDL", "RETR 1", "TOP 1 0", "DELE 1", "RSET", "NOOP" })
            {
                session.Command(command).Should().StartWith("-ERR", command);
            }
        }

        [Fact]
        public void Capa_AdvertisesTopAndResponseCodes()
        {
            using var session = harness.Raw();
            var (status, lines) = session.MultiLine("CAPA");
            status.Should().StartWith("+OK");
            lines.Should().Contain(new[] { "USER", "TOP", "UIDL", "RESP-CODES", "AUTH-RESP-CODE" });
        }

        // ---------------- zakres wiadomości ----------------

        [Fact]
        public async Task TwoUsersWithDifferentRules_SeeOnlyTheirOwnScope()
        {
            await SeedMessages();

            using (var aliceClient = harness.Login("alice", AlicePassword))
            {
                Subjects(aliceClient).Should().Equal("alice-other-mailbox", "for-alice", "for-both");
            }

            using (var bobClient = harness.Login("bob", BobPassword))
            {
                Subjects(bobClient).Should().Equal("for-bob", "for-both");
            }
        }

        [Fact]
        public async Task UserWithoutRules_SeesNothing()
        {
            await SeedMessages();
            var carol = World.CreateUser("carol");
            World.SetPassword(carol.Id, "Pop3-Haslo-Zolte-2026");

            using var client = harness.Login("carol", "Pop3-Haslo-Zolte-2026");
            client.Count.Should().Be(0);
        }

        [Fact]
        public async Task Administrator_SeesLegacyDefaultMailboxInbox()
        {
            await SeedMessages();

            using var client = harness.Login("admin", AdminPassword);
            Subjects(client).Should().Equal("for-alice", "for-bob", "for-both", "for-nobody");
        }

        [Fact]
        public async Task StatListUidl_CountOnlyMessagesInScope()
        {
            await SeedMessages();

            using var session = harness.Raw();
            session.Login("bob", BobPassword).Should().BeTrue();
            session.Command("STAT").Should().MatchRegex(@"^\+OK 2 \d+$");
            session.MultiLine("LIST").Lines.Should().HaveCount(2);
            session.MultiLine("UIDL").Lines.Should().HaveCount(2);
            session.Command("LIST 3").Should().StartWith("-ERR");
            session.Command("UIDL 3").Should().StartWith("-ERR");
            session.MultiLine("RETR 3").Status.Should().StartWith("-ERR");
            session.MultiLine("TOP 3 0").Status.Should().StartWith("-ERR");
            session.MultiLine("RETR 0").Status.Should().StartWith("-ERR");
            session.MultiLine("RETR abc").Status.Should().StartWith("-ERR");
        }

        [Fact]
        public async Task Uidl_IsStableBetweenSessions()
        {
            await SeedMessages();

            string[] first, second;
            using (var client = harness.Login("alice", AlicePassword))
            {
                first = client.GetMessageUids().ToArray();
            }

            using (var client = harness.Login("alice", AlicePassword))
            {
                second = client.GetMessageUids().ToArray();
            }

            first.Should().HaveCount(3).And.Equal(second);
        }

        [Fact]
        public async Task Top_ReturnsHeadersAndRequestedBodyLines_InScopeOnly()
        {
            await World.AddMessage("for-alice", new[] { "alice@example.com" });

            using var client = harness.Login("alice", AlicePassword);
            var headers = client.GetMessageHeaders(0);
            headers["Subject"].Should().Be("for-alice");

            using var session = harness.Raw();
            session.Login("alice", AlicePassword).Should().BeTrue();
            var (status, lines) = session.MultiLine("TOP 1 0");
            status.Should().StartWith("+OK");
            lines.Should().Contain("Subject: for-alice");
            lines.Last().Should().BeEmpty("TOP n 0 kończy się pustą linią po nagłówkach");
        }

        // ---------------- DELE ----------------

        [Fact]
        public async Task Dele_IsDisabledByDefault_EvenForAdministrator()
        {
            var ids = await SeedMessages();

            using (var session = harness.Raw())
            {
                session.Login("admin", AdminPassword).Should().BeTrue();
                session.Command("DELE 1").Should().Be("-ERR Deleting messages over POP3 is disabled on this server");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            World.Find(ids["for-alice"]).Should().NotBeNull();
        }

        [Fact]
        public void Pop3DeleteEnabled_IsOffByDefault()
        {
            new ServerOptions().Pop3DeleteEnabled.Should().BeFalse();
            new ServerOptions().Pop3AllowAnonymous.Should().BeFalse();
        }
    }

    /// <summary>Etap 9: DELE po jawnym włączeniu <see cref="ServerOptions.Pop3DeleteEnabled"/>.</summary>
    public class Pop3AclDeleteEnabledTests : IDisposable
    {
        private readonly Pop3AclHarness harness = new Pop3AclHarness(o => o.Pop3DeleteEnabled = true);
        private readonly AppUser alice;
        private readonly AppUser bob;
        private readonly AppUser admin;

        public Pop3AclDeleteEnabledTests()
        {
            alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = harness.World.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = harness.World.CreateUser("admin", Role.AdministratorId);
            harness.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);
            harness.World.SetPassword(bob.Id, Pop3AclTests.BobPassword);
            harness.World.SetPassword(admin.Id, Pop3AclTests.AdminPassword);
        }

        public void Dispose() => harness.Dispose();

        private AclWorld World => harness.World;

        private RawPop3Session LoginRaw(string user, string password)
        {
            var session = harness.Raw();
            session.Login(user, password).Should().BeTrue();
            return session;
        }

        /// <summary>Numer wiadomości o danym temacie w maildropie sesji (z nagłówków TOP).</summary>
        private static int NumberOf(RawPop3Session session, string subject)
        {
            foreach (string line in session.MultiLine("LIST").Lines)
            {
                int number = int.Parse(line.Split(' ')[0]);
                if (session.MultiLine($"TOP {number} 0").Lines.Contains("Subject: " + subject))
                {
                    return number;
                }
            }

            throw new InvalidOperationException("Message not in maildrop: " + subject);
        }

        [Fact]
        public async Task UserWithoutServerDeletePermission_DeletesOnlyFromOwnView()
        {
            var id = await World.AddMessage("for-both", new[] { "alice@example.com", "bob@example.com" });
            World.UpdateUser(alice.Id, u => u.CanDeleteMessages = false);

            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                session.Command("DELE 1").Should().StartWith("+OK");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            World.Find(id).Should().NotBeNull("DELE nie usuwa fizycznej wiadomości ani nie zabiera jej innym użytkownikom");
            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                session.Command("STAT").Should().StartWith("+OK 0 ");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            using (var session = LoginRaw("bob", Pop3AclTests.BobPassword))
            {
                session.Command("STAT").Should().StartWith("+OK 1 ");
                session.Command("QUIT").Should().StartWith("+OK");
            }
        }

        [Fact]
        public async Task UserDele_RemovesFromOwnMaildropOnQuit_AndKeepsMessageForOthers()
        {
            var forBoth = await World.AddMessage("for-both", new[] { "alice@example.com", "bob@example.com" });
            var forBob = await World.AddMessage("for-bob", new[] { "bob@example.com" });
            var forAlice = await World.AddMessage("for-alice", new[] { "alice@example.com" });
            harness.Connected.Add("c-alice", alice.Id);
            harness.Connected.Add("c-bob", bob.Id);
            harness.Connected.Add("c-admin", admin.Id);

            using (var client = harness.Login("alice", Pop3AclTests.AlicePassword))
            {
                client.Count.Should().Be(2);
                int index = Enumerable.Range(0, client.Count).Single(i => client.GetMessage(i).Subject == "for-both");
                client.DeleteMessage(index);

                // RFC 1939: DELE tylko oznacza, usunięcie przy QUIT.
                World.Find(forBoth).Should().NotBeNull();
                harness.Sent.Should().BeEmpty();
                client.Disconnect(true);
            }

            World.Find(forBoth).Should().NotBeNull("DELE dotyczy indywidualnego widoku użytkownika");
            World.Find(forBob).Should().NotBeNull();
            World.Find(forAlice).Should().NotBeNull();
            using (var again = harness.Login("alice", Pop3AclTests.AlicePassword))
            {
                again.Count.Should().Be(1);
                again.GetMessage(0).Subject.Should().Be("for-alice");
            }

            using (var bobClient = harness.Login("bob", Pop3AclTests.BobPassword))
            {
                bobClient.Count.Should().Be(2);
            }
        }

        [Fact]
        public async Task AdministratorDele_StillDeletesPhysically()
        {
            var id = await World.AddMessage("for-admin-box", new[] { "x@example.com" });

            using (var session = LoginRaw("admin", Pop3AclTests.AdminPassword))
            {
                session.Command("DELE 1").Should().StartWith("+OK");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            World.Find(id).Should().BeNull();
        }

        [Fact]
        public async Task Rset_UnmarksMessages_NothingIsDeleted()
        {
            var id = await World.AddMessage("for-alice", new[] { "alice@example.com" });

            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                session.Command("DELE 1").Should().StartWith("+OK");
                session.Command("STAT").Should().StartWith("+OK 0 ");
                session.MultiLine("RETR 1").Status.Should().StartWith("-ERR");
                session.Command("DELE 1").Should().StartWith("-ERR");
                session.Command("RSET").Should().StartWith("+OK");
                session.Command("STAT").Should().StartWith("+OK 1 ");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            World.Find(id).Should().NotBeNull();
        }

        [Fact]
        public async Task ConnectionDroppedWithoutQuit_NothingIsDeleted()
        {
            var id = await World.AddMessage("for-alice", new[] { "alice@example.com" });

            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                session.Command("DELE 1").Should().StartWith("+OK");
            }

            await Task.Delay(300);
            World.Find(id).Should().NotBeNull();
        }

        [Fact]
        public async Task DeletePermissionRevokedBeforeQuit_StillOnlyRemovesFromOwnView()
        {
            var id = await World.AddMessage("for-alice", new[] { "alice@example.com" });

            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                session.Command("DELE 1").Should().StartWith("+OK");
                // ADR-059: DELE użytkownika to indywidualne usunięcie, więc nie zależy od uprawnienia serwerowego.
                World.UpdateUser(alice.Id, u => u.CanDeleteMessages = false);
                session.Command("QUIT").Should().StartWith("+OK");
            }

            World.Find(id).Should().NotBeNull("wiadomość zostaje na serwerze");
            (await World.FoldersOf(id, alice)).Should().Equal(new[] { "Deleted Items" }, "usunięcie trafia do Elementów usuniętych użytkownika");
        }

        [Fact]
        public async Task MessageLeavingScopeBeforeQuit_IsNotDeleted()
        {
            var id = await World.AddMessage("for-alice", new[] { "alice@example.com" });
            var kept = await World.AddMessage("for-bob", new[] { "bob@example.com" });
            World.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "bob@example.com");

            using (var session = LoginRaw("alice", Pop3AclTests.AlicePassword))
            {
                int number = NumberOf(session, "for-bob");
                session.Command($"DELE {number}").Should().StartWith("+OK");

                using (var db = World.NewContext())
                {
                    db.AccessRules.RemoveRange(db.AccessRules.Where(r => r.Value == "bob@example.com" && r.Group.UserId == alice.Id));
                    db.SaveChanges();
                }

                session.Command("QUIT").Should().StartWith("-ERR");
            }

            World.Find(kept).Should().NotBeNull();
            World.Find(id).Should().NotBeNull();
        }

        [Fact]
        public async Task Administrator_DeletesFromLegacyMailbox()
        {
            var id = await World.AddMessage("for-nobody", new[] { "carol@example.com" });

            using (var client = harness.Login("admin", Pop3AclTests.AdminPassword))
            {
                client.Count.Should().Be(1);
                client.DeleteMessage(0);
                client.Disconnect(true);
            }

            World.Find(id).Should().BeNull();
        }
    }

    /// <summary>Etap 9: zmiany konta, reguł i wiadomości w trakcie sesji POP3 działają od następnego polecenia.</summary>
    public class Pop3AclSessionChangesTests : IDisposable
    {
        private readonly Pop3AclHarness harness = new Pop3AclHarness();
        private readonly AppUser alice;

        public Pop3AclSessionChangesTests()
        {
            alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            harness.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);
        }

        public void Dispose() => harness.Dispose();

        private AclWorld World => harness.World;

        private RawPop3Session LoginRaw()
        {
            var session = harness.Raw();
            session.Login("alice", Pop3AclTests.AlicePassword).Should().BeTrue();
            return session;
        }

        [Fact]
        public async Task AccountDisabledDuringSession_NextCommandFailsAndSessionCloses()
        {
            await World.AddMessage("for-alice", new[] { "alice@example.com" });
            using var session = LoginRaw();
            session.Command("STAT").Should().StartWith("+OK 1 ");

            World.SetEnabled(alice.Id, false);

            session.MultiLine("RETR 1").Status.Should().StartWith("-ERR [AUTH]");
            session.IsClosedByServer().Should().BeTrue();
        }

        [Fact]
        public async Task PasswordChangedDuringSession_NextCommandFailsAndSessionCloses()
        {
            await World.AddMessage("for-alice", new[] { "alice@example.com" });
            using var session = LoginRaw();

            World.SetPassword(alice.Id, "Pop3-Haslo-Nowe-2026");

            session.Command("NOOP").Should().StartWith("-ERR [AUTH]");
            session.IsClosedByServer().Should().BeTrue();
        }

        [Fact]
        public async Task RuleRemovedDuringSession_MessageDisappears_OtherNumbersStay()
        {
            await World.AddMessage("for-alice", new[] { "alice@example.com" });
            await World.AddMessage("for-bob", new[] { "bob@example.com" });
            World.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "bob@example.com");

            using var session = LoginRaw();
            session.MultiLine("LIST").Lines.Should().HaveCount(2);

            using (var db = World.NewContext())
            {
                db.AccessRules.RemoveRange(db.AccessRules.Where(r => r.Value == "bob@example.com"));
                db.SaveChanges();
            }

            session.Command("STAT").Should().StartWith("+OK 1 ");
            var remaining = session.MultiLine("LIST").Lines.Single();
            int keptNumber = int.Parse(remaining.Split(' ')[0]);
            int lostNumber = keptNumber == 1 ? 2 : 1;
            session.MultiLine($"RETR {lostNumber}").Status.Should().StartWith("-ERR");
            var (status, lines) = session.MultiLine($"RETR {keptNumber}");
            status.Should().StartWith("+OK");
            lines.Should().Contain("Subject: for-alice");
        }

        [Fact]
        public async Task NewMessagesDuringSession_AreNotAddedToMaildrop_ButVisibleInNextSession()
        {
            await World.AddMessage("first", new[] { "alice@example.com" });
            using (var session = LoginRaw())
            {
                await World.AddMessage("second", new[] { "alice@example.com" });
                session.Command("STAT").Should().StartWith("+OK 1 ", "RFC 1939: maildrop ustalony przy logowaniu");
            }

            using var next = LoginRaw();
            next.Command("STAT").Should().StartWith("+OK 2 ");
        }

        [Fact]
        public async Task MessageDeletedElsewhereDuringSession_Disappears()
        {
            var id = await World.AddMessage("for-alice", new[] { "alice@example.com" });
            using var session = LoginRaw();

            using (var db = World.NewContext())
            {
                db.Messages.Remove(db.Messages.Single(m => m.Id == id));
                db.SaveChanges();
            }

            session.Command("STAT").Should().StartWith("+OK 0 ");
            session.MultiLine("RETR 1").Status.Should().StartWith("-ERR");
        }
    }

    /// <summary>Etap 9: anonimowy POP3 po jawnym włączeniu <see cref="ServerOptions.Pop3AllowAnonymous"/>.</summary>
    public class Pop3AclAnonymousTests : IDisposable
    {
        private readonly Pop3AclHarness harness = new Pop3AclHarness(o =>
        {
            o.Pop3AllowAnonymous = true;
            o.Pop3DeleteEnabled = true;
        });

        public Pop3AclAnonymousTests()
        {
            var alice = harness.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            harness.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);
        }

        public void Dispose() => harness.Dispose();

        [Fact]
        public async Task AnonymousLogin_SeesDefaultMailboxReadOnly()
        {
            var id = await harness.World.AddMessage("for-nobody", new[] { "carol@example.com" });
            await harness.World.AddMessage("other-mailbox", new[] { "carol@example.com" }, "Other");

            using (var session = harness.Raw())
            {
                session.Login("anyone", "anything").Should().BeTrue();
                session.Command("STAT").Should().StartWith("+OK 1 ");
                session.MultiLine("RETR 1").Lines.Should().Contain("Subject: for-nobody");
                session.Command("DELE 1").Should().StartWith("-ERR Permission denied");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            harness.World.Find(id).Should().NotBeNull();
        }

        [Fact]
        public void ExistingAccountWithWrongPassword_IsStillRejected()
        {
            using var session = harness.Raw();
            session.Login("alice", "zle-haslo").Should().BeFalse();
        }
    }

    /// <summary>Etap 9: <c>Pop3SecureConnectionRequired</c> (w upstream bez działania) blokuje USER/PASS bez TLS.</summary>
    public class Pop3AclSecureConnectionRequiredTests : IDisposable
    {
        private readonly Pop3AclHarness harness = new Pop3AclHarness(o => { o.Pop3SecureConnectionRequired = true; o.Pop3TlsMode = TlsMode.StartTls; });

        public void Dispose() => harness.Dispose();

        [Fact]
        public void UserAndPassWithoutTls_AreRejected_AndCapaDoesNotAdvertiseUser()
        {
            var alice = harness.World.CreateUser("alice");
            harness.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);

            using var session = harness.Raw();
            session.MultiLine("CAPA").Lines.Should().NotContain("USER");
            session.Command("USER alice").Should().StartWith("-ERR [AUTH] A secure connection is required");
            session.Command("PASS " + Pop3AclTests.AlicePassword).Should().StartWith("-ERR");
        }
    }

    /// <summary>Round 5: the administrator can accept the risk (Pop3SecureConnectionRequired = false) and clear-text login works again.</summary>
    public class Pop3AclSecureConnectionAcceptedRiskTests : IDisposable
    {
        private readonly Pop3AclHarness harness = new Pop3AclHarness(o => { o.Pop3SecureConnectionRequired = false; o.Pop3TlsMode = TlsMode.StartTls; });

        public void Dispose() => harness.Dispose();

        [Fact]
        public void RequiredSwitchedOff_ClearTextLoginIsAccepted()
        {
            var alice = harness.World.CreateUser("alice");
            harness.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);

            using var session = harness.Raw();
            session.Login("alice", Pop3AclTests.AlicePassword).Should().BeTrue();
        }
    }
}
