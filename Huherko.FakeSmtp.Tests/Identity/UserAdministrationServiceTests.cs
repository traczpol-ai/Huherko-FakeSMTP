using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Zarządzanie użytkownikami przez administratora (etap 4, ADR-020).</summary>
    public class UserAdministrationServiceTests : IDisposable
    {
        private const string Password = AccountServiceTests.Password;
        private const string TempPassword = "Tymczasowe-Haslo-Zielone7";

        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly AccountServiceTests.ManualTimeProvider clock = new AccountServiceTests.ManualTimeProvider(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
        private readonly AppPasswordHasher hasher = new AppPasswordHasher();
        private readonly CapturingLoggerProvider logs = new CapturingLoggerProvider();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private UserAdministrationService NewService(FakeSmtpDbContext context) =>
            new UserAdministrationService(context, hasher, new PasswordPolicy(), clock,
                LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<UserAdministrationService>());

        private async Task<T> With<T>(Func<UserAdministrationService, Task<T>> action)
        {
            await using var context = NewContext();
            return await action(NewService(context));
        }

        private async Task<AppUser> AddUser(string userName, int roleId = Role.UserId, bool enabled = true)
        {
            await using var context = NewContext();
            var user = new AppUser
            {
                UserName = userName,
                NormalizedUserName = AppUser.NormalizeUserName(userName),
                RoleId = roleId,
                IsEnabled = enabled,
            };
            hasher.SetPassword(user, Password);
            context.AppUsers.Add(user);
            await context.SaveChangesAsync();
            return user;
        }

        private async Task<AppUser> Reload(Guid id)
        {
            await using var context = NewContext();
            return await context.AppUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);
        }

        private static CreateUserCommand NewUserCommand(string userName = "bob", string role = Role.UserName,
            string password = TempPassword, string confirm = null) => new()
        {
            UserName = userName,
            DisplayName = "Bob Builder",
            Role = role,
            Password = password,
            ConfirmPassword = confirm ?? password,
        };

        [Fact]
        public async Task Create_StoresHashOnly_RequiresPasswordChange_PermissionsDefaultOff()
        {
            var admin = await AddUser("admin", Role.AdministratorId);

            var result = await With(s => s.CreateAsync(admin.Id, NewUserCommand()));

            result.Succeeded.Should().BeTrue();
            result.User.Role.Should().Be(Role.UserName);
            result.User.MustChangePassword.Should().BeTrue();
            result.User.CanDeleteMessages.Should().BeFalse();
            result.User.CanMarkMessagesRead.Should().BeFalse();
            result.User.IsEnabled.Should().BeTrue();

            var stored = await Reload(result.User.Id);
            stored.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain(TempPassword);
            hasher.VerifyPassword(stored, TempPassword).Should().NotBe(PasswordCheckResult.Failed);
            logs.Messages.Should().NotContain(m => m.Contains(TempPassword));
        }

        [Fact]
        public async Task Create_ViewNeverExposesHashOrStamp()
        {
            typeof(AdminUserView).GetProperties().Select(p => p.Name).Should()
                .NotContain(new[] { nameof(AppUser.PasswordHash), nameof(AppUser.SecurityStamp), nameof(AppUser.FailedLoginCount) });
            await Task.CompletedTask;
        }

        [Theory]
        [InlineData("", TempPassword, null)]
        [InlineData("bad name", TempPassword, null)]
        [InlineData("-dash", TempPassword, null)]
        [InlineData("bob", "short", null)]
        [InlineData("bob", TempPassword, "Inne-Haslo-Potwierdzenia1")]
        public async Task Create_InvalidInput_IsRejected_WithoutLeakingPassword(string userName, string password, string confirm)
        {
            var admin = await AddUser("admin", Role.AdministratorId);

            var result = await With(s => s.CreateAsync(admin.Id, NewUserCommand(userName, password: password, confirm: confirm)));

            result.Outcome.Should().Be(UserAdminOutcome.Invalid);
            result.Errors.Should().NotBeEmpty();
            result.Errors.Should().NotContain(e => e.Contains(password));
            (await With(s => s.ListAsync())).Should().HaveCount(1);
        }

        [Fact]
        public async Task Create_UnknownRole_IsRejected()
        {
            var admin = await AddUser("admin", Role.AdministratorId);

            var result = await With(s => s.CreateAsync(admin.Id, NewUserCommand(role: "Root")));

            result.Outcome.Should().Be(UserAdminOutcome.Invalid);
        }

        [Fact]
        public async Task Create_DuplicateLogin_CaseInsensitive_IsConflict()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            await AddUser("bob");

            var result = await With(s => s.CreateAsync(admin.Id, NewUserCommand("BOB")));

            result.Outcome.Should().Be(UserAdminOutcome.DuplicateUserName);
        }

        [Fact]
        public async Task Update_RoleAndPermissions_ChangeSecurityStamp_DisplayNameDoesNot()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");

            var renamed = await With(s => s.UpdateAsync(admin.Id, bob.Id, new UpdateUserCommand { DisplayName = "Robert" }));
            renamed.Succeeded.Should().BeTrue();
            renamed.SessionsRevoked.Should().BeFalse();
            (await Reload(bob.Id)).SecurityStamp.Should().Be(bob.SecurityStamp);

            var granted = await With(s => s.UpdateAsync(admin.Id, bob.Id, new UpdateUserCommand
            {
                CanDeleteMessages = true,
                CanMarkMessagesRead = true,
                Role = Role.AdministratorName,
            }));

            granted.Succeeded.Should().BeTrue();
            granted.SessionsRevoked.Should().BeTrue();
            granted.User.Role.Should().Be(Role.AdministratorName);
            var stored = await Reload(bob.Id);
            stored.CanDeleteMessages.Should().BeTrue();
            stored.CanMarkMessagesRead.Should().BeTrue();
            stored.SecurityStamp.Should().NotBe(bob.SecurityStamp);
            stored.DisplayName.Should().Be("Robert");
        }

        [Fact]
        public async Task Disable_InvalidatesSession()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");

            var result = await With(s => s.UpdateAsync(admin.Id, bob.Id, new UpdateUserCommand { IsEnabled = false }));

            result.Succeeded.Should().BeTrue();
            await using var context = NewContext();
            var account = new AccountService(context, hasher, new PasswordPolicy(), timeProvider: clock);
            (await account.FindActiveUserAsync(bob.Id, bob.SecurityStamp)).Should().BeNull();
            (await account.CheckPasswordSignInAsync("bob", Password)).Succeeded.Should().BeFalse();
        }

        [Fact]
        public async Task Admin_CannotDemoteDisableOrDeleteSelf()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            await AddUser("admin2", Role.AdministratorId);

            (await With(s => s.UpdateAsync(admin.Id, admin.Id, new UpdateUserCommand { Role = Role.UserName })))
                .Outcome.Should().Be(UserAdminOutcome.Forbidden);
            (await With(s => s.UpdateAsync(admin.Id, admin.Id, new UpdateUserCommand { IsEnabled = false })))
                .Outcome.Should().Be(UserAdminOutcome.Forbidden);
            (await With(s => s.DeleteAsync(admin.Id, admin.Id)))
                .Outcome.Should().Be(UserAdminOutcome.Forbidden);
            (await With(s => s.ResetPasswordAsync(admin.Id, admin.Id, TempPassword, TempPassword)))
                .Outcome.Should().Be(UserAdminOutcome.Invalid);

            var stored = await Reload(admin.Id);
            stored.IsAdministrator.Should().BeTrue();
            stored.IsEnabled.Should().BeTrue();
        }

        [Fact]
        public async Task LastActiveAdministrator_CannotBeDemotedDisabledOrDeleted_ByAnotherAdmin()
        {
            // admin2 jest wyłączony, więc "admin" jest jedynym aktywnym administratorem. Działa jako aktor admin2
            // (np. sesja sprzed wyłączenia nie przejdzie walidacji cookie, ale serwis i tak musi się bronić).
            var admin = await AddUser("admin", Role.AdministratorId);
            var disabledAdmin = await AddUser("admin2", Role.AdministratorId, enabled: false);

            (await With(s => s.UpdateAsync(disabledAdmin.Id, admin.Id, new UpdateUserCommand { Role = Role.UserName })))
                .Outcome.Should().Be(UserAdminOutcome.Forbidden);
            (await With(s => s.UpdateAsync(disabledAdmin.Id, admin.Id, new UpdateUserCommand { IsEnabled = false })))
                .Outcome.Should().Be(UserAdminOutcome.Forbidden);
            var delete = await With(s => s.DeleteAsync(disabledAdmin.Id, admin.Id));
            delete.Outcome.Should().Be(UserAdminOutcome.Forbidden);
            delete.Errors.Should().Contain(UserAdministrationService.LastAdminError);

            (await Reload(admin.Id)).Should().NotBeNull();
        }

        [Fact]
        public async Task AdminWithAnotherActiveAdmin_CanBeDemoted_AndDisabledAdminCanBeDeleted()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var admin2 = await AddUser("admin2", Role.AdministratorId);
            var disabledAdmin = await AddUser("admin3", Role.AdministratorId, enabled: false);

            (await With(s => s.UpdateAsync(admin.Id, admin2.Id, new UpdateUserCommand { Role = Role.UserName })))
                .Succeeded.Should().BeTrue();
            (await With(s => s.DeleteAsync(admin.Id, disabledAdmin.Id))).Succeeded.Should().BeTrue();
            (await Reload(disabledAdmin.Id)).Should().BeNull();
        }

        [Fact]
        public async Task ParallelDemotions_OfTwoLastAdmins_LeaveOneActiveAdmin()
        {
            var a = await AddUser("admin-a", Role.AdministratorId);
            var b = await AddUser("admin-b", Role.AdministratorId);

            // Każdy degraduje drugiego jednocześnie; najwyżej jedna operacja może się udać.
            var results = await Task.WhenAll(
                With(s => s.UpdateAsync(a.Id, b.Id, new UpdateUserCommand { Role = Role.UserName })),
                With(s => s.UpdateAsync(b.Id, a.Id, new UpdateUserCommand { Role = Role.UserName })));

            results.Count(r => r.Succeeded).Should().Be(1);
            await using var context = NewContext();
            (await context.AppUsers.CountAsync(u => u.RoleId == Role.AdministratorId && u.IsEnabled)).Should().Be(1);
        }

        [Fact]
        public async Task ResetPassword_ForcesChange_RevokesSessions_ClearsLockout_AndNeverLogsPassword()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");
            await using (var context = NewContext())
            {
                var tracked = await context.AppUsers.SingleAsync(u => u.Id == bob.Id);
                tracked.LockoutEnd = clock.GetUtcNow().UtcDateTime.AddMinutes(10);
                tracked.FailedLoginCount = 3;
                await context.SaveChangesAsync();
            }

            var result = await With(s => s.ResetPasswordAsync(admin.Id, bob.Id, TempPassword, TempPassword));

            result.Succeeded.Should().BeTrue();
            result.SessionsRevoked.Should().BeTrue();
            result.User.MustChangePassword.Should().BeTrue();
            result.User.IsLockedOut.Should().BeFalse();
            var stored = await Reload(bob.Id);
            stored.SecurityStamp.Should().NotBe(bob.SecurityStamp);
            hasher.VerifyPassword(stored, TempPassword).Should().NotBe(PasswordCheckResult.Failed);
            hasher.VerifyPassword(stored, Password).Should().Be(PasswordCheckResult.Failed);
            logs.Messages.Should().NotContain(m => m.Contains(TempPassword));

            // Po zalogowaniu hasłem tymczasowym użytkownik ma zaległą zmianę hasła (inne API = 403).
            await using var ctx = NewContext();
            var login = await new AccountService(ctx, hasher, new PasswordPolicy(), timeProvider: clock)
                .CheckPasswordSignInAsync("bob", TempPassword);
            login.Succeeded.Should().BeTrue();
            AppAuth.MustChangePassword(AppAuth.CreatePrincipal(login.User)).Should().BeTrue();
        }

        [Fact]
        public async Task ResetPassword_WeakPassword_IsRejected()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");

            var result = await With(s => s.ResetPasswordAsync(admin.Id, bob.Id, "bob123456789", "bob123456789"));

            result.Outcome.Should().Be(UserAdminOutcome.Invalid);
            (await Reload(bob.Id)).SecurityStamp.Should().Be(bob.SecurityStamp);
        }

        [Fact]
        public async Task Unlock_ClearsLockout()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");
            await using (var context = NewContext())
            {
                var tracked = await context.AppUsers.SingleAsync(u => u.Id == bob.Id);
                tracked.LockoutEnd = clock.GetUtcNow().UtcDateTime.AddMinutes(10);
                await context.SaveChangesAsync();
            }

            (await With(s => s.GetAsync(bob.Id))).IsLockedOut.Should().BeTrue();
            var result = await With(s => s.UnlockAsync(admin.Id, bob.Id));

            result.User.IsLockedOut.Should().BeFalse();
            (await Reload(bob.Id)).LockoutEnd.Should().BeNull();
        }

        [Fact]
        public async Task Operations_OnMissingUser_ReturnNotFound()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var missing = Guid.NewGuid();

            (await With(s => s.UpdateAsync(admin.Id, missing, new UpdateUserCommand { IsEnabled = false }))).Outcome
                .Should().Be(UserAdminOutcome.NotFound);
            (await With(s => s.ResetPasswordAsync(admin.Id, missing, TempPassword, TempPassword))).Outcome
                .Should().Be(UserAdminOutcome.NotFound);
            (await With(s => s.UnlockAsync(admin.Id, missing))).Outcome.Should().Be(UserAdminOutcome.NotFound);
            (await With(s => s.DeleteAsync(admin.Id, missing))).Outcome.Should().Be(UserAdminOutcome.NotFound);
            (await With(s => s.GetAsync(missing))).Should().BeNull();
        }

        private sealed class CapturingLoggerProvider : ILoggerProvider
        {
            public List<string> Messages { get; } = new();

            public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

            public void Dispose()
            {
            }

            private sealed class CapturingLogger(List<string> messages) : ILogger
            {
                public IDisposable BeginScope<TState>(TState state) => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                    Func<TState, Exception, string> formatter)
                {
                    lock (messages)
                    {
                        messages.Add(formatter(state, exception));
                    }
                }
            }
        }

        [Fact]
        public async Task Update_UserName_IsStoredNewLoginWorksOldOneDoesNotAndAdminRightsStay()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var other = await AddUser("second-admin", Role.AdministratorId);
            string oldStamp = (await Reload(admin.Id)).SecurityStamp;

            var result = await With(s => s.UpdateAsync(other.Id, admin.Id, new UpdateUserCommand { UserName = "  Szef.IT  " }));

            result.Succeeded.Should().BeTrue();
            var reloaded = await Reload(admin.Id);
            reloaded.UserName.Should().Be("Szef.IT");
            reloaded.NormalizedUserName.Should().Be(AppUser.NormalizeUserName("Szef.IT"));
            reloaded.RoleId.Should().Be(Role.AdministratorId, "uprawnienia nie zależą od nazwy loginu");
            reloaded.IsEnabled.Should().BeTrue();
            reloaded.SecurityStamp.Should().NotBe(oldStamp, "sesje ze starym loginem tracą ważność");

            await using var context = NewContext();
            (await context.AppUsers.AnyAsync(u => u.NormalizedUserName == AppUser.NormalizeUserName("admin"))).Should().BeFalse("stary login nie jest już akceptowany");
            (await context.AppUsers.AnyAsync(u => u.NormalizedUserName == AppUser.NormalizeUserName("szef.it"))).Should().BeTrue();
        }

        [Fact]
        public async Task Update_UserName_DuplicateOrInvalid_IsRejectedAndChangesNothing()
        {
            var admin = await AddUser("admin", Role.AdministratorId);
            var bob = await AddUser("bob");

            var duplicate = await With(s => s.UpdateAsync(admin.Id, bob.Id, new UpdateUserCommand { UserName = "ADMIN" }));
            var invalid = await With(s => s.UpdateAsync(admin.Id, bob.Id, new UpdateUserCommand { UserName = "zły login!" }));

            duplicate.Outcome.Should().Be(UserAdminOutcome.DuplicateUserName);
            invalid.Outcome.Should().Be(UserAdminOutcome.Invalid);
            (await Reload(bob.Id)).UserName.Should().Be("bob");
        }

        [Fact]
        public async Task Update_UserName_OnlyCaseChange_IsAllowed()
        {
            var admin = await AddUser("admin", Role.AdministratorId);

            var result = await With(s => s.UpdateAsync(admin.Id, admin.Id, new UpdateUserCommand { UserName = "Admin" }));

            result.Succeeded.Should().BeTrue();
            (await Reload(admin.Id)).UserName.Should().Be("Admin");
        }
    }
}
