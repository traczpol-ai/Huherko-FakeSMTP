using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Logowanie hasłem, blokada po nieudanych próbach i zmiana hasła (etap 3c, ADR-019).</summary>
    public class AccountServiceTests : IDisposable
    {
        internal const string Password = AdminBootstrapServiceTests.GoodPassword;
        private const string NewPassword = "Czerwony-Tramwaj-Na-Moscie9";

        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly ManualTimeProvider clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        private readonly AppPasswordHasher hasher = new AppPasswordHasher();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private AccountService NewService(FakeSmtpDbContext context) =>
            new AccountService(context, hasher, new PasswordPolicy(),
                new LoginLockoutOptions { MaxFailedAttempts = 3, LockoutDuration = TimeSpan.FromMinutes(10) }, clock);

        private async Task<AppUser> AddUser(string userName = "alice", bool enabled = true, bool mustChange = false,
            int roleId = Role.UserId)
        {
            await using var context = NewContext();
            var user = new AppUser
            {
                UserName = userName,
                NormalizedUserName = AppUser.NormalizeUserName(userName),
                RoleId = roleId,
                IsEnabled = enabled,
                MustChangePassword = mustChange,
            };
            hasher.SetPassword(user, Password);
            context.AppUsers.Add(user);
            await context.SaveChangesAsync();
            return user;
        }

        private async Task<AppUser> Reload(Guid id)
        {
            await using var context = NewContext();
            return await context.AppUsers.AsNoTracking().SingleAsync(u => u.Id == id);
        }

        private async Task<LoginResult> Login(string userName, string password)
        {
            await using var context = NewContext();
            return await NewService(context).CheckPasswordSignInAsync(userName, password);
        }

        [Fact]
        public async Task Login_CorrectPassword_Succeeds_CaseInsensitiveLogin_AndRecordsLastLogin()
        {
            var user = await AddUser();

            var result = await Login("  ALICE ", Password);

            result.Succeeded.Should().BeTrue();
            result.User.Id.Should().Be(user.Id);
            result.User.Role.Name.Should().Be(Role.UserName);
            (await Reload(user.Id)).LastLoginAt.Should().Be(clock.GetUtcNow().UtcDateTime);
        }

        [Theory]
        [InlineData("alice", "wrong-password-123")]
        [InlineData("nobody", Password)]
        [InlineData("alice", "")]
        [InlineData("", Password)]
        [InlineData(null, null)]
        public async Task Login_BadCredentials_FailsWithGenericOutcome(string userName, string password)
        {
            await AddUser();

            var result = await Login(userName, password);

            result.Outcome.Should().Be(LoginOutcome.InvalidCredentials);
            result.User.Should().BeNull();
        }

        [Fact]
        public async Task Login_DisabledAccount_FailsEvenWithCorrectPassword()
        {
            await AddUser(enabled: false);

            (await Login("alice", Password)).Outcome.Should().Be(LoginOutcome.InvalidCredentials);
        }

        [Fact]
        public async Task Login_AfterMaxFailures_LocksAccount_AndRefusesCorrectPassword()
        {
            var user = await AddUser();

            (await Login("alice", "bad-1-password")).Outcome.Should().Be(LoginOutcome.InvalidCredentials);
            (await Login("alice", "bad-2-password")).Outcome.Should().Be(LoginOutcome.InvalidCredentials);
            (await Reload(user.Id)).FailedLoginCount.Should().Be(2);
            (await Login("alice", "bad-3-password")).Outcome.Should().Be(LoginOutcome.InvalidCredentials);

            var locked = await Reload(user.Id);
            locked.LockoutEnd.Should().Be(clock.GetUtcNow().UtcDateTime.AddMinutes(10));
            locked.FailedLoginCount.Should().Be(0);

            (await Login("alice", Password)).Outcome.Should().Be(LoginOutcome.LockedOut);

            clock.Advance(TimeSpan.FromMinutes(9));
            (await Login("alice", Password)).Outcome.Should().Be(LoginOutcome.LockedOut);
            (await Reload(user.Id)).LockoutEnd.Should().Be(locked.LockoutEnd, "próby w czasie blokady jej nie przedłużają");
        }

        [Fact]
        public async Task Login_AfterLockoutExpires_Succeeds_AndResetsCounters()
        {
            var user = await AddUser();
            for (int i = 0; i < 3; i++)
            {
                await Login("alice", "bad-password-" + i);
            }

            clock.Advance(TimeSpan.FromMinutes(10).Add(TimeSpan.FromSeconds(1)));

            (await Login("alice", Password)).Succeeded.Should().BeTrue();
            var after = await Reload(user.Id);
            after.LockoutEnd.Should().BeNull();
            after.FailedLoginCount.Should().Be(0);
        }

        [Fact]
        public async Task Login_Success_ResetsFailureCounter()
        {
            var user = await AddUser();
            await Login("alice", "bad-password-1");
            await Login("alice", "bad-password-2");

            (await Login("alice", Password)).Succeeded.Should().BeTrue();
            (await Reload(user.Id)).FailedLoginCount.Should().Be(0);
        }

        [Fact]
        public async Task FindActiveUser_ReturnsUser_OnlyForMatchingStampAndEnabledAccount()
        {
            var user = await AddUser();
            await using var context = NewContext();
            var service = NewService(context);

            (await service.FindActiveUserAsync(user.Id, user.SecurityStamp)).Should().NotBeNull();
            (await service.FindActiveUserAsync(user.Id, "other-stamp")).Should().BeNull();
            (await service.FindActiveUserAsync(user.Id, null)).Should().BeNull();
            (await service.FindActiveUserAsync(Guid.NewGuid(), user.SecurityStamp)).Should().BeNull();

            await context.AppUsers.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsEnabled, false));
            (await service.FindActiveUserAsync(user.Id, user.SecurityStamp)).Should().BeNull("wyłączone konto traci sesje");
        }

        [Fact]
        public async Task ChangePassword_Success_ChangesStamp_ClearsMustChange_AndNewPasswordWorks()
        {
            var user = await AddUser(mustChange: true);
            await using (var context = NewContext())
            {
                var result = await NewService(context).ChangePasswordAsync(user.Id, Password, NewPassword, NewPassword);
                result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors));
            }

            var after = await Reload(user.Id);
            after.MustChangePassword.Should().BeFalse();
            after.SecurityStamp.Should().NotBe(user.SecurityStamp, "zmiana hasła unieważnia inne sesje");
            (await Login("alice", Password)).Succeeded.Should().BeFalse();
            (await Login("alice", NewPassword)).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task ChangePassword_WrongCurrentPassword_IsRejected_AndCountsTowardsLockout()
        {
            var user = await AddUser();
            await using var context = NewContext();

            var result = await NewService(context).ChangePasswordAsync(user.Id, "not-my-password", NewPassword, NewPassword);

            result.Outcome.Should().Be(ChangePasswordOutcome.WrongCurrentPassword);
            var after = await Reload(user.Id);
            after.FailedLoginCount.Should().Be(1);
            after.SecurityStamp.Should().Be(user.SecurityStamp);
        }

        [Theory]
        [InlineData(NewPassword, "Inne-Potwierdzenie-12345")]
        [InlineData("short", "short")]
        [InlineData("alice-alice-alice", "alice-alice-alice")]
        [InlineData(Password, Password)]
        public async Task ChangePassword_InvalidNewPassword_IsRejected_WithoutLeakingIt(string newPassword, string confirm)
        {
            var user = await AddUser();
            await using var context = NewContext();

            var result = await NewService(context).ChangePasswordAsync(user.Id, Password, newPassword, confirm);

            result.Outcome.Should().Be(ChangePasswordOutcome.Invalid);
            result.Errors.Should().NotBeEmpty();
            result.Errors.Should().NotContain(e => e.Contains(newPassword));
            (await Reload(user.Id)).SecurityStamp.Should().Be(user.SecurityStamp);
        }

        [Fact]
        public async Task ChangePassword_UnknownOrDisabledUser_ReturnsUserNotFound()
        {
            var user = await AddUser(enabled: false);
            await using var context = NewContext();
            var service = NewService(context);

            (await service.ChangePasswordAsync(user.Id, Password, NewPassword, NewPassword)).Outcome
                .Should().Be(ChangePasswordOutcome.UserNotFound);
            (await service.ChangePasswordAsync(Guid.NewGuid(), Password, NewPassword, NewPassword)).Outcome
                .Should().Be(ChangePasswordOutcome.UserNotFound);
        }

        internal sealed class ManualTimeProvider : TimeProvider
        {
            private DateTimeOffset now;

            public ManualTimeProvider(DateTimeOffset start) => now = start;

            public override DateTimeOffset GetUtcNow() => now;

            public void Advance(TimeSpan by) => now = now.Add(by);
        }
    }
}
