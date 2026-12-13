using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.Acl;
using Huherko.FakeSmtp.Tests.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Audit
{
    /// <summary>Szczegóły zdarzeń: biała lista kluczy, przycinanie, znaki sterujące (etap 14, ADR-033).</summary>
    public class AuditDetailsTests
    {
        [Theory]
        [InlineData("password")]
        [InlineData("newPassword")]
        [InlineData("relayPassword")]
        [InlineData("token")]
        [InlineData("apiToken")]
        [InlineData("passwordHash")]
        [InlineData("securityStamp")]
        [InlineData("privateKey")]
        [InlineData("secret")]
        [InlineData("cookie")]
        [InlineData("credentials")]
        [InlineData("pwd")]
        public void SecretLookingKeys_AreRejected(string key)
        {
            Action add = () => new AuditDetails().Add(key, "value");
            add.Should().Throw<ArgumentException>().WithMessage("*secret*");
        }

        [Theory]
        [InlineData("")]
        [InlineData("with space")]
        [InlineData("1abc")]
        [InlineData("a-b")]
        public void MalformedKeys_AreRejected(string key)
        {
            Action add = () => new AuditDetails().Add(key, "value");
            add.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void Values_AreTruncated_AndControlCharactersRemoved()
        {
            var details = new AuditDetails()
                .Add("text", new string('x', 1000))
                .Add("multiline", "line1\r\nline2")
                .Add("list", Enumerable.Range(0, 80).Select(i => "item" + i).ToList())
                .Add("skipped", null);

            var json = JsonDocument.Parse(details.ToJson()).RootElement;
            json.GetProperty("text").GetString().Length.Should().Be(AuditDetails.MaxStringLength + 1);
            json.GetProperty("multiline").GetString().Should().Be("line1  line2");
            json.GetProperty("list").GetArrayLength().Should().Be(AuditDetails.MaxListItems + 1);
            json.GetProperty("list")[AuditDetails.MaxListItems].GetString().Should().Be("… (+30)");
            json.TryGetProperty("skipped", out _).Should().BeFalse();
        }

        [Fact]
        public void EveryAction_HasKnownCategory()
        {
            AuditActions.All.Should().OnlyHaveUniqueItems();
            AuditActions.Categories.Should().BeEquivalentTo(new[] { "acl", "acl_object", "api_token", "audit", "auth", "export", "listener", "message", "mail_rule", "passkey", "settings", "user", "user_group" });
            AuditActions.All.Should().OnlyContain(a => a.Length <= AuditModelConfiguration.ActionMaxLength);
        }
    }

    /// <summary>Zapis, uzupełnianie aktora i append-only na poziomie bazy (etap 14, ADR-033).</summary>
    public class AuditLogStorageTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private static HttpContext RequestFrom(AppUser user, string ip)
        {
            var http = AclWorld.HttpContextFor(user);
            http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            return http;
        }

        [Fact]
        public async Task Record_FillsActorChannelAndCanonicalIp_FromRequest()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var log = world.AuditLogFor(RequestFrom(admin, "::ffff:10.1.2.3"));

            await log.RecordAsync(new AuditEntry(AuditActions.UserUnlocked).Target(AuditTargets.User, Guid.Empty, "bob").With("note", "x"));

            var e = world.AuditEvents().Single();
            e.ActorUserId.Should().Be(admin.Id);
            e.ActorName.Should().Be("admin");
            e.Channel.Should().Be(AuditChannels.Web);
            e.SourceIp.Should().Be("10.1.2.3");
            e.Category.Should().Be("user");
            e.Outcome.Should().Be("Success");
            e.TargetName.Should().Be("bob");
            JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("note").GetString().Should().Be("x");
        }

        [Fact]
        public async Task UnknownActor_IsNotReplacedByLoggedInUser_AndActorNameIsLookedUpById()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var bob = world.CreateUser("bob");
            var log = world.AuditLogFor(RequestFrom(admin, "127.0.0.1"));

            await log.RecordAsync(new AuditEntry(AuditActions.LoginFailed, AuditOutcome.Failure) { ActorUnknown = true });
            await log.RecordAsync(new AuditEntry(AuditActions.UserUpdated).Actor(bob.Id, null));

            var events = world.AuditEvents();
            events[0].ActorUserId.Should().BeNull();
            events[0].ActorName.Should().BeNull();
            events[1].ActorName.Should().Be("bob");
        }

        [Fact]
        public async Task SystemEntry_IgnoresRequest()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var log = world.AuditLogFor(RequestFrom(admin, "127.0.0.1"));

            await log.RecordAsync(AuditEntry.System(AuditActions.MessagesPurgedByRetention));

            var e = world.AuditEvents().Single();
            e.ActorUserId.Should().BeNull();
            e.ActorName.Should().Be("system");
            e.Channel.Should().Be(AuditChannels.System);
            e.SourceIp.Should().BeNull();
        }

        [Fact]
        public async Task WriteFailure_DoesNotThrow_AndIsCounted()
        {
            var broken = new DbContextOptionsBuilder<FakeSmtpDbContext>().UseSqlite("Data Source=/nonexistent-dir/x/audit.db").Options;
            var log = new AuditLog(broken);

            Func<Task> record = () => log.RecordAsync(new AuditEntry(AuditActions.Logout));

            await record.Should().NotThrowAsync();
            log.FailureCount.Should().Be(1);
            log.LastFailureAt.Should().NotBeNull();
        }

        [Fact]
        public async Task AuditEvents_CannotBeUpdatedOrDeleted()
        {
            await world.AuditLogFor().RecordAsync(new AuditEntry(AuditActions.Logout));
            using var context = world.NewContext();

            Action update = () => context.Database.ExecuteSqlRaw("UPDATE \"AuditEvents\" SET \"Action\" = 'x'");
            Action delete = () => context.Database.ExecuteSqlRaw("DELETE FROM \"AuditEvents\"");
            update.Should().Throw<SqliteException>().WithMessage("*append-only*");
            delete.Should().Throw<SqliteException>().WithMessage("*append-only*");

            var row = context.AuditEvents.Single();
            row.Action = AuditActions.UserDeleted;
            Func<Task> save = () => context.SaveChangesAsync();
            await save.Should().ThrowAsync<DbUpdateException>();

            world.AuditEvents().Single().Action.Should().Be(AuditActions.Logout);
        }
    }

    /// <summary>
    /// Zdarzenia logowania, kont, reguł i usuwania wiadomości (etap 14). Każdy test sprawdza też, że hasła nie trafiają
    /// do żadnej kolumny audytu.
    /// </summary>
    public class AuditEventsTests : IDisposable
    {
        private const string Password = AccountServiceTests.Password;
        private const string TempPassword = "Tymczasowe-Haslo-Zielone7";
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private void ShouldNotContainSecrets(params string[] secrets)
        {
            foreach (AuditEvent e in world.AuditEvents())
            {
                string all = string.Join("|", e.Action, e.ActorName, e.Channel, e.SourceIp, e.TargetType, e.TargetId, e.TargetName, e.DetailsJson);
                foreach (string secret in secrets)
                {
                    all.Should().NotContain(secret, $"audit event {e.Action} must not contain a secret");
                }
            }
        }

        private AccountService Accounts(FakeSmtpDbContext context, HttpContext http = null) =>
            new AccountService(context, new AppPasswordHasher(), new PasswordPolicy(), new LoginLockoutOptions { MaxFailedAttempts = 3 },
                null, null, world.AuditLogFor(http));

        [Fact]
        public async Task Logins_AreAudited_WithoutPasswords()
        {
            var bob = world.CreateUser("bob");
            world.SetPassword(bob.Id, Password);
            var http = AclWorld.HttpContextFor(null);
            http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");

            using (var context = world.NewContext())
            {
                var accounts = Accounts(context, http);
                (await accounts.CheckPasswordSignInAsync("bob", Password)).Succeeded.Should().BeTrue();
                (await accounts.CheckPasswordSignInAsync("nobody", "Typed-Password-As-Login-1")).Succeeded.Should().BeFalse();
                (await accounts.CheckPasswordSignInAsync("Typed-Password-As-Login-2", "x")).Succeeded.Should().BeFalse();
                for (int i = 0; i < 3; i++)
                {
                    (await accounts.CheckPasswordSignInAsync("bob", "Wrong-Password-" + i)).Succeeded.Should().BeFalse();
                }

                (await accounts.CheckPasswordSignInAsync("bob", Password)).Outcome.Should().Be(LoginOutcome.LockedOut);
                (await accounts.CheckPasswordSignInAsync("bob", Password, "IMAP", "198.51.100.7")).Outcome.Should().Be(LoginOutcome.LockedOut);
            }

            var events = world.AuditEvents();
            events.Select(e => e.Action).Should().Equal(
                AuditActions.LoginSucceeded,
                AuditActions.LoginFailed, AuditActions.LoginFailed,
                AuditActions.LoginFailed, AuditActions.LoginFailed, AuditActions.LoginFailed, AuditActions.AccountLockedOut,
                AuditActions.LoginRejectedLockedOut, AuditActions.LoginRejectedLockedOut);

            events[0].ActorName.Should().Be("bob");
            events[0].SourceIp.Should().Be("192.0.2.10");
            events[0].Channel.Should().Be(AuditChannels.Web);
            events[1].DetailsJson.Should().Contain("unknown_user");
            events[1].TargetName.Should().BeNull("the typed login is not recorded for unknown users");
            events[3].ActorName.Should().BeNull("a failed attempt has no confirmed actor");
            events[3].TargetName.Should().Be("bob");
            events[3].DetailsJson.Should().Contain("bad_password");
            events[6].Outcome.Should().Be("Success");
            events[7].Outcome.Should().Be("Denied");
            events[8].Channel.Should().Be(AuditChannels.Imap);
            events[8].SourceIp.Should().Be("198.51.100.7");

            ShouldNotContainSecrets(Password, "Wrong-Password", "Typed-Password-As-Login");
        }

        [Fact]
        public async Task MailLoginWithPasswordChangeRequired_IsDenied_NotSucceeded()
        {
            var bob = world.CreateUser("bob");
            world.SetPassword(bob.Id, Password);
            world.UpdateUser(bob.Id, u => u.MustChangePassword = true);

            using (var context = world.NewContext())
            {
                (await Accounts(context).CheckPasswordSignInAsync("bob", Password, "POP3", "10.0.0.1")).Succeeded.Should().BeTrue();
            }

            var e = world.AuditEvents().Single();
            e.Action.Should().Be(AuditActions.LoginFailed);
            e.Outcome.Should().Be("Denied");
            e.DetailsJson.Should().Contain("password_change_required");
        }

        [Fact]
        public async Task OwnPasswordChange_IsAudited_WithoutPasswords()
        {
            var bob = world.CreateUser("bob");
            world.SetPassword(bob.Id, Password);
            const string newPassword = "Czerwony-Tramwaj-Na-Moscie9";

            using (var context = world.NewContext())
            {
                var accounts = Accounts(context);
                (await accounts.ChangePasswordAsync(bob.Id, "Wrong-Current-Password-1", newPassword, newPassword)).Succeeded.Should().BeFalse();
                (await accounts.ChangePasswordAsync(bob.Id, Password, "short", "short")).Succeeded.Should().BeFalse();
                (await accounts.ChangePasswordAsync(bob.Id, Password, newPassword, newPassword)).Succeeded.Should().BeTrue();
            }

            world.AuditEvents().Select(e => (e.Action, e.Outcome)).Should().Equal(
                (AuditActions.PasswordChangeFailed, "Failure"),
                (AuditActions.PasswordChangeFailed, "Failure"),
                (AuditActions.PasswordChanged, "Success"));
            ShouldNotContainSecrets(Password, newPassword, "Wrong-Current-Password", "short\"");
        }

        [Fact]
        public async Task UserAdministration_IsAudited_WithChangedFieldsAndWithoutPasswords()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var http = AclWorld.HttpContextFor(admin);
            http.Connection.RemoteIpAddress = IPAddress.Loopback;
            const string resetPassword = "Reset-Haslo-Pomaranczowe-3";

            Guid bobId;
            using (var context = world.NewContext())
            {
                var service = new UserAdministrationService(context, new AppPasswordHasher(), new PasswordPolicy(), null, null, world.AuditLogFor(http));
                var created = await service.CreateAsync(admin.Id, new CreateUserCommand
                {
                    UserName = "bob", DisplayName = "Bob", Role = Role.UserName, Password = TempPassword, ConfirmPassword = TempPassword,
                });
                created.Succeeded.Should().BeTrue();
                bobId = created.User.Id;
                (await service.UpdateAsync(admin.Id, bobId, new UpdateUserCommand { CanDeleteMessages = true, IsEnabled = false })).Succeeded.Should().BeTrue();
                (await service.ResetPasswordAsync(admin.Id, bobId, resetPassword, resetPassword)).Succeeded.Should().BeTrue();
                (await service.UnlockAsync(admin.Id, bobId)).Succeeded.Should().BeTrue();
                (await service.UpdateAsync(admin.Id, admin.Id, new UpdateUserCommand { IsEnabled = false })).Succeeded.Should().BeFalse();
                (await service.DeleteAsync(admin.Id, bobId)).Succeeded.Should().BeTrue();
            }

            var events = world.AuditEvents();
            events.Select(e => (e.Action, e.Outcome)).Should().Equal(
                (AuditActions.UserCreated, "Success"),
                (AuditActions.UserUpdated, "Success"),
                (AuditActions.UserPasswordReset, "Success"),
                (AuditActions.UserUnlocked, "Success"),
                (AuditActions.UserUpdated, "Denied"),
                (AuditActions.UserDeleted, "Success"));
            events.Should().OnlyContain(e => e.ActorUserId == admin.Id && e.ActorName == "admin" && e.SourceIp == "127.0.0.1");
            events[0].TargetName.Should().Be("bob");
            events[0].TargetId.Should().Be(bobId.ToString());
            var update = JsonDocument.Parse(events[1].DetailsJson).RootElement;
            update.GetProperty("changedFields").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("IsEnabled", "CanDeleteMessages");
            update.GetProperty("isEnabled").GetBoolean().Should().BeFalse();
            events[4].DetailsJson.Should().Contain("self_admin_removal");
            events[5].TargetName.Should().Be("bob", "the deleted account name stays in the audit log");
            ShouldNotContainSecrets(TempPassword, resetPassword);
        }

        [Fact]
        public async Task AccessRuleReplacement_RecordsAddedAndRemovedRules()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "old@example.com"));

            using (var context = world.NewContext())
            {
                var service = new AccessRuleAdministrationService(context, new MessageAccessService(context), null,
                    world.AuditLogFor(AclWorld.HttpContextFor(admin)));
                var result = await service.ReplaceAsync(admin.Id, bob.Id, new AccessRulesInput
                {
                    Rules = new List<AccessRuleInput>
                    {
                        new() { Type = "RECIPIENT_EMAIL", Value = "New@Example.com" },
                        new() { Type = "SENDER_DOMAIN", Value = "partner.example" },
                    },
                });
                result.Succeeded.Should().BeTrue();
            }

            var e = world.AuditEvents().Single();
            e.Action.Should().Be(AuditActions.AccessRulesReplaced);
            e.ActorName.Should().Be("admin");
            e.TargetName.Should().Be("bob");
            var details = JsonDocument.Parse(e.DetailsJson).RootElement;
            details.GetProperty("added").EnumerateArray().Select(x => x.GetString())
                .Should().BeEquivalentTo("RECIPIENT_EMAIL=new@example.com", "SENDER_DOMAIN=partner.example");
            details.GetProperty("removed").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("RECIPIENT_EMAIL=old@example.com");
            details.GetProperty("ruleCount").GetInt32().Should().Be(2);
        }

        [Fact]
        public async Task WebMessageDeletion_IsAudited_OnlyWhenSomethingWasDeleted()
        {
            var bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            var mine = await world.AddMessage("mine", new[] { "bob@example.com" });
            var other = await world.AddMessage("not-mine", new[] { "alice@example.com" });
            await world.AddMessage("mine-2", new[] { "bob@example.com" });

            await world.MessagesControllerFor(bob).Delete(mine);
            Func<Task> outOfScope = () => world.MessagesControllerFor(bob).Delete(other);
            await outOfScope.Should().ThrowAsync<System.IO.FileNotFoundException>();
            await world.MessagesControllerFor(bob).DeleteAll("Default");

            var events = world.AuditEvents();
            events.Select(e => e.Action).Should().Equal(AuditActions.MessageDeleted, AuditActions.MailboxMessagesDeleted);
            events[0].TargetId.Should().Be(mine.ToString());
            events[0].TargetName.Should().Be("mine");
            events[0].ActorName.Should().Be("bob");
            var all = JsonDocument.Parse(events[1].DetailsJson).RootElement;
            all.GetProperty("messageCount").GetInt32().Should().Be(1, "only messages in bob's scope are counted");
            all.GetProperty("scope").GetString().Should().Be("acl");
            world.Find(other).Should().NotBeNull();
        }
    }

    /// <summary>Usuwanie i logowanie przez POP3 i IMAP trafia do audytu z kanałem i IP (etap 14).</summary>
    public class MailProtocolAuditTests : IDisposable
    {
        private readonly Pop3AclHarness pop3 = new Pop3AclHarness(o => o.Pop3DeleteEnabled = true);

        public void Dispose() => pop3.Dispose();

        [Fact]
        public async Task Pop3DeleOnQuit_AndLogin_AreAudited()
        {
            var alice = pop3.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            pop3.World.SetPassword(alice.Id, Pop3AclTests.AlicePassword);
            var id = await pop3.World.AddMessage("for-alice", new[] { "alice@example.com" });

            using (var session = pop3.Raw())
            {
                session.Login("alice", "Wrong-Pop3-Password-1").Should().BeFalse();
            }

            using (var session = pop3.Raw())
            {
                session.Login("alice", Pop3AclTests.AlicePassword).Should().BeTrue();
                session.Command("DELE 1").Should().StartWith("+OK");
                session.Command("QUIT").Should().StartWith("+OK");
            }

            var events = pop3.World.AuditEvents();
            events.Select(e => e.Action).Should().Equal(AuditActions.LoginFailed, AuditActions.LoginSucceeded, AuditActions.MessageTrashed);
            events.Should().OnlyContain(e => e.Channel == AuditChannels.Pop3 && e.SourceIp == "127.0.0.1");
            events[2].TargetId.Should().Be(id.ToString());
            events[2].ActorName.Should().Be("alice");
            events[2].DetailsJson.Should().Contain("\"mailbox\":\"Default\"");
            string.Join("|", events.Select(e => e.DetailsJson)).Should().NotContain("Wrong-Pop3-Password").And.NotContain(Pop3AclTests.AlicePassword);
        }

        [Fact]
        public async Task ImapDeletedFlag_IsAudited()
        {
            using var imap = new ImapAclHarness();
            var admin = imap.World.CreateUser("admin", Role.AdministratorId);
            const string password = "Imap-Haslo-Czerwone-2026";
            imap.World.SetPassword(admin.Id, password);
            var id = await imap.World.AddMessage("to-delete", new[] { "someone@example.com" });

            using (var client = imap.Login("admin", password))
            {
                client.Inbox.Open(FolderAccess.ReadWrite);
                client.Inbox.AddFlags(0, MessageFlags.Deleted, true);
                client.Disconnect(true);
            }

            var events = imap.World.AuditEvents();
            events.Select(e => e.Action).Should().Equal(AuditActions.LoginSucceeded, AuditActions.MessageDeleted);
            events.Should().OnlyContain(e => e.Channel == AuditChannels.Imap && e.ActorName == "admin" && e.SourceIp == "127.0.0.1");
            events[1].TargetId.Should().Be(id.ToString());
            imap.World.Find(id).Should().BeNull();
        }
    }
}
