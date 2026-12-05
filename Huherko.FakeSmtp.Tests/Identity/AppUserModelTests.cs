using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Model użytkowników/ról na prawdziwym SQLite po migracjach (ADR-016).</summary>
    public class AppUserModelTests : IDisposable
    {
        private const string PreviousMigration = "20261103111652_EnforceUniqueMailboxFolderNames";
        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private static AppUser NewUser(string userName) => new AppUser
        {
            UserName = userName,
            NormalizedUserName = AppUser.NormalizeUserName(userName),
        };

        [Fact]
        public async Task Migration_SeedsSystemRoles()
        {
            await using var context = NewContext();

            var roles = await context.Roles.OrderBy(r => r.Id).ToListAsync();

            roles.Select(r => (r.Id, r.Name, r.NormalizedName, r.IsSystem)).Should().Equal(
                (Role.AdministratorId, "Administrator", "ADMINISTRATOR", true),
                (Role.UserId, "User", "USER", true));
        }

        [Fact]
        public async Task NewUser_DefaultsToUserRoleWithoutExtraPermissions()
        {
            await using (var context = NewContext())
            {
                context.AppUsers.Add(NewUser("Jan.Kowalski"));
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                var user = await context.AppUsers.Include(u => u.Role).SingleAsync();
                user.Role.Name.Should().Be(Role.UserName);
                user.IsAdministrator.Should().BeFalse();
                user.IsEnabled.Should().BeTrue();
                user.CanMarkMessagesRead.Should().BeFalse("uprawnienie nadaje tylko administrator");
                user.CanDeleteMessages.Should().BeFalse("uprawnienie nadaje tylko administrator");
                user.PasswordHash.Should().BeNull();
                user.SecurityStamp.Should().NotBeNullOrEmpty();
                user.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
            }
        }

        [Fact]
        public async Task AdminGrantedPermissionsAndDisabledFlag_RoundTrip()
        {
            var original = NewUser("ola");
            original.RoleId = Role.AdministratorId;
            original.IsEnabled = false;
            original.CanMarkMessagesRead = true;
            original.CanDeleteMessages = true;
            original.LockoutEnd = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var context = NewContext())
            {
                context.AppUsers.Add(original);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                var user = await context.AppUsers.SingleAsync();
                user.IsAdministrator.Should().BeTrue();
                user.IsEnabled.Should().BeFalse();
                user.CanMarkMessagesRead.Should().BeTrue();
                user.CanDeleteMessages.Should().BeTrue();
                user.LockoutEnd.Should().Be(original.LockoutEnd);
            }
        }

        [Fact]
        public async Task PasswordHash_IsStoredInDatabaseWithoutPlaintext()
        {
            const string password = "Tajne-Haslo-Testowe-42";
            var user = NewUser("jan");
            new AppPasswordHasher().SetPassword(user, password);

            await using (var context = NewContext())
            {
                context.AppUsers.Add(user);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                var stored = await context.AppUsers.SingleAsync();
                stored.PasswordHash.Should().NotContain(password);
                new AppPasswordHasher().VerifyPassword(stored, password).Should().Be(PasswordCheckResult.Success);
            }
        }

        [Fact]
        public async Task UserName_IsUniqueCaseInsensitively()
        {
            await using var context = NewContext();
            context.AppUsers.Add(NewUser("jan"));
            await context.SaveChangesAsync();

            context.AppUsers.Add(NewUser(" JAN "));
            Func<Task> act = () => context.SaveChangesAsync();

            await act.Should().ThrowAsync<DbUpdateException>();
        }

        [Fact]
        public async Task Role_InUse_CannotBeDeleted()
        {
            await using (var seed = NewContext())
            {
                seed.AppUsers.Add(NewUser("jan"));
                await seed.SaveChangesAsync();
            }

            // Nowy kontekst bez śledzonych użytkowników: ograniczenie musi wymusić baza (FK RESTRICT), nie EF.
            await using var context = NewContext();
            context.Roles.Remove(await context.Roles.SingleAsync(r => r.Id == Role.UserId));
            Func<Task> act = () => context.SaveChangesAsync();

            await act.Should().ThrowAsync<DbUpdateException>();
        }

        [Fact]
        public async Task DeletingUser_DeletesApiTokens()
        {
            await using (var context = NewContext())
            {
                var user = NewUser("automat");
                user.ApiTokens.Add(new ApiToken { Name = "CI", TokenPrefix = "s4d_abcd", TokenHash = new string('a', 64) });
                context.AppUsers.Add(user);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                (await context.ApiTokens.CountAsync()).Should().Be(1);
                context.AppUsers.Remove(await context.AppUsers.SingleAsync());
                await context.SaveChangesAsync();
                (await context.ApiTokens.CountAsync()).Should().Be(0);
            }
        }

        [Fact]
        public async Task ApiTokenHash_IsUnique()
        {
            await using var context = NewContext();
            var user = NewUser("automat");
            user.ApiTokens.Add(new ApiToken { Name = "A", TokenPrefix = "s4d_1", TokenHash = "same" });
            user.ApiTokens.Add(new ApiToken { Name = "B", TokenPrefix = "s4d_2", TokenHash = "same" });
            context.AppUsers.Add(user);

            Func<Task> act = () => context.SaveChangesAsync();

            await act.Should().ThrowAsync<DbUpdateException>();
        }

        [Fact]
        public async Task Migration_DownThenUp_KeepsExistingDataAndRecreatesTables()
        {
            await using (var context = NewContext())
            {
                context.Mailboxes.Add(new Mailbox { Name = "Default" });
                context.AppUsers.Add(NewUser("jan"));
                await context.SaveChangesAsync();

                var migrator = context.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                Func<Task> queryUsers = () => context.AppUsers.CountAsync();
                await queryUsers.Should().ThrowAsync<Exception>("tabela AppUsers została usunięta w Down");
                (await context.Database.GetAppliedMigrationsAsync()).Last().Should().Be(PreviousMigration);

                await context.Database.MigrateAsync();
            }

            await using (var context = NewContext())
            {
                (await context.Mailboxes.CountAsync(m => m.Name == "Default")).Should().Be(1);
                (await context.AppUsers.CountAsync()).Should().Be(0);
                (await context.Roles.CountAsync()).Should().Be(2);
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            }
        }
    }
}
