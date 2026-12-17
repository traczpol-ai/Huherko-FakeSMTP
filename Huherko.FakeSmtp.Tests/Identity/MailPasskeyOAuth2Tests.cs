using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.MailAccess;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>RA-008: konta z wymaganym passkey nie logują się hasłem w IMAP/POP3/SMTP, tylko OAuth2 (XOAUTH2) tokenem API.</summary>
    public class MailPasskeyOAuth2Tests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private AppUser User(string name, bool passkeyRequired, int role = Role.UserId)
        {
            var user = world.CreateUser(name, role);
            world.SetPassword(user.Id, AccountServiceTests.Password);
            if (passkeyRequired)
            {
                world.UpdateUser(user.Id, u => u.PasskeyRequired = true);
            }

            return world.NewContext().AppUsers.Single(u => u.Id == user.Id);
        }

        private AccountService Accounts() => new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());

        private ApiTokenService Tokens() =>
            new ApiTokenService(world.NewContext(), world.AuditLogFor(), new AccountServiceTests.ManualTimeProvider(DateTimeOffset.UtcNow));

        [Theory]
        [InlineData(MailProtocol.Imap)]
        [InlineData(MailProtocol.Pop3)]
        public async Task PasswordLogin_IsRefused_ForAccountWithRequiredPasskey(MailProtocol protocol)
        {
            var alice = User("alice", passkeyRequired: true);
            using var db = world.NewContext();

            var (outcome, identity) = await MailAuthenticator.LoginAsync(Accounts(), db, alice.UserName, AccountServiceTests.Password,
                new ServerOptions { ImapAllowAnonymous = true, Pop3AllowAnonymous = true }, protocol, "127.0.0.1");

            outcome.Should().Be(MailLoginOutcome.Failed, "the password is not a second factor, and an existing account never falls back to anonymous");
            identity.Should().BeNull();
        }

        [Fact]
        public async Task PasswordLogin_IsRefused_WhenSsoOnly_ExceptForAdministrator()
        {
            var bob = User("bob", passkeyRequired: false);
            var admin = User("root", passkeyRequired: false, role: Role.AdministratorId);
            using (var setup = world.NewContext())
            {
                setup.EntraTenants.Add(new EntraTenant { Id = Guid.NewGuid(), Name = "T", TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString(), IsEnabled = true });
                setup.EntraSettings.Add(new EntraSettings { LocalLoginEnabled = false });
                await setup.SaveChangesAsync();
            }

            using var db = world.NewContext();
            (await MailAuthenticator.LoginAsync(Accounts(), db, bob.UserName, AccountServiceTests.Password, new ServerOptions(), MailProtocol.Imap, null))
                .Outcome.Should().Be(MailLoginOutcome.Failed);
            (await MailAuthenticator.LoginAsync(Accounts(), db, admin.UserName, AccountServiceTests.Password, new ServerOptions(), MailProtocol.Pop3, null))
                .Outcome.Should().Be(MailLoginOutcome.Succeeded);
        }

        [Fact]
        public async Task PasswordLogin_StillWorks_WithoutPasskeyRequirement_AndForAdministrator()
        {
            var bob = User("bob", passkeyRequired: false);
            var admin = User("root", passkeyRequired: true, role: Role.AdministratorId);
            using var db = world.NewContext();

            (await MailAuthenticator.LoginAsync(Accounts(), db, bob.UserName, AccountServiceTests.Password, new ServerOptions(), MailProtocol.Imap, null))
                .Outcome.Should().Be(MailLoginOutcome.Succeeded);
            (await MailAuthenticator.LoginAsync(Accounts(), db, admin.UserName, AccountServiceTests.Password, new ServerOptions(), MailProtocol.Imap, null))
                .Outcome.Should().Be(MailLoginOutcome.Succeeded, "administrators are exempt from the passkey requirement");
        }

        [Fact]
        public async Task TokenLogin_Succeeds_ForAccountWithRequiredPasskey()
        {
            var alice = User("alice", passkeyRequired: true);
            var created = await Tokens().CreateAsync(alice.Id, "Thunderbird", 30);

            var (outcome, identity) = await MailAuthenticator.LoginWithTokenAsync(Tokens(), "ALICE", created.Secret, MailProtocol.Imap);

            outcome.Should().Be(MailLoginOutcome.Succeeded);
            identity.UserId.Should().Be(alice.Id);
        }

        [Fact]
        public async Task TokenLogin_IsRefused_ForOtherUsersLogin_RevokedToken_AndGarbage()
        {
            var alice = User("alice", passkeyRequired: true);
            User("bob", passkeyRequired: false);
            var created = await Tokens().CreateAsync(alice.Id, "Thunderbird", 30);

            (await MailAuthenticator.LoginWithTokenAsync(Tokens(), "bob", created.Secret, MailProtocol.Imap)).Outcome
                .Should().Be(MailLoginOutcome.Failed, "the token belongs to another account");
            (await MailAuthenticator.LoginWithTokenAsync(Tokens(), "alice", "fakesmtp_00000000_" + new string('a', 43), MailProtocol.Pop3)).Outcome
                .Should().Be(MailLoginOutcome.Failed);
            (await MailAuthenticator.LoginWithTokenAsync(Tokens(), "alice", "hunter2", MailProtocol.Pop3)).Outcome.Should().Be(MailLoginOutcome.Failed);
            (await MailAuthenticator.LoginWithTokenAsync(Tokens(), "alice", "", MailProtocol.Pop3)).Outcome.Should().Be(MailLoginOutcome.Failed);

            (await Tokens().RevokeAsync(alice.Id, created.Token.Id, false)).Should().BeTrue();
            (await MailAuthenticator.LoginWithTokenAsync(Tokens(), "alice", created.Secret, MailProtocol.Imap)).Outcome
                .Should().Be(MailLoginOutcome.Failed, "a revoked token stops working");
        }

        [Fact]
        public void XOAuth2Parser_ReadsUserAndBearerToken()
        {
            string response = "user=alice@example.test\u0001auth=Bearer fakesmtp_abcd1234_xyz\u0001\u0001";
            XOAuth2Parser.TryParse(response, out string user, out string token).Should().BeTrue();
            user.Should().Be("alice@example.test");
            token.Should().Be("fakesmtp_abcd1234_xyz");

            XOAuth2Parser.TryParseBase64(Convert.ToBase64String(Encoding.UTF8.GetBytes(response)), out user, out token).Should().BeTrue();
            user.Should().Be("alice@example.test");
        }

        [Theory]
        [InlineData("")]
        [InlineData("not base64 !!")]
        [InlineData("dXNlcj1hbGljZQE=")]
        public void XOAuth2Parser_RejectsMalformedInput(string input)
        {
            XOAuth2Parser.TryParseBase64(input, out _, out _).Should().BeFalse();
        }
    }
}
