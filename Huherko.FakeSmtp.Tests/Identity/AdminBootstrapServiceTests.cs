using System;
using System.IO;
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
    /// <summary>Bootstrap pierwszego administratora na prawdziwym SQLite po migracjach (etap 3b, ADR-004).</summary>
    public class AdminBootstrapServiceTests : IDisposable
    {
        internal const string GoodPassword = "Zielony-Most-Nad-Wisla7";

        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly string tokenDir = Path.Combine(Path.GetTempPath(), "fakesmtp-bootstrap-" + Guid.NewGuid().ToString("N"));
        private readonly BootstrapTokenStore tokenStore;

        public AdminBootstrapServiceTests()
        {
            tokenStore = new BootstrapTokenStore(Path.Combine(tokenDir, BootstrapTokenStore.DefaultFileName));
        }

        public void Dispose()
        {
            db.Dispose();
            if (Directory.Exists(tokenDir))
            {
                Directory.Delete(tokenDir, true);
            }
        }

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private AdminBootstrapService NewService(FakeSmtpDbContext context) =>
            new AdminBootstrapService(context, new AppPasswordHasher(), new PasswordPolicy(), tokenStore);

        [Fact]
        public async Task Migration_SeedsOpenSystemState()
        {
            await using var context = NewContext();
            var state = await context.SystemState.SingleAsync();
            state.Id.Should().Be(SystemState.SingletonId);
            state.BootstrapCompleted.Should().BeFalse();
        }

        [Fact]
        public async Task FreshDatabase_BootstrapIsOpen_AndHasNoDefaultAdministrator()
        {
            await using var context = NewContext();
            (await NewService(context).IsBootstrapOpenAsync()).Should().BeTrue();
            (await context.AppUsers.CountAsync()).Should().Be(0, "brak domyślnego konta i hasła");
        }

        [Fact]
        public async Task Create_AddsAdministratorWithHashedPassword_AndClosesBootstrap()
        {
            await using (var context = NewContext())
            {
                var result = await NewService(context).CreateFirstAdministratorAsync(" Admin ", GoodPassword, GoodPassword, "web");
                result.Outcome.Should().Be(BootstrapOutcome.Created);
            }

            await using (var context = NewContext())
            {
                var admin = await context.AppUsers.SingleAsync();
                admin.UserName.Should().Be("Admin");
                admin.NormalizedUserName.Should().Be("ADMIN");
                admin.IsAdministrator.Should().BeTrue();
                admin.IsEnabled.Should().BeTrue();
                admin.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain(GoodPassword);
                new AppPasswordHasher().VerifyPassword(admin, GoodPassword).Should().Be(PasswordCheckResult.Success);

                var state = await context.SystemState.SingleAsync();
                state.BootstrapCompleted.Should().BeTrue();
                state.BootstrapCompletedVia.Should().Be("web");
                state.BootstrapCompletedAt.Should().NotBeNull();

                (await NewService(context).IsBootstrapOpenAsync()).Should().BeFalse();
            }
        }

        [Fact]
        public async Task SecondCreate_IsRefused_AndDoesNotAddUser()
        {
            await using var context = NewContext();
            var service = NewService(context);
            (await service.CreateFirstAdministratorAsync("admin", GoodPassword, GoodPassword, "cli")).Succeeded.Should().BeTrue();

            var second = await service.CreateFirstAdministratorAsync("intruz", "Inne-Mocne-Haslo-2026", "Inne-Mocne-Haslo-2026", "web");

            second.Outcome.Should().Be(BootstrapOutcome.Closed);
            (await context.AppUsers.CountAsync()).Should().Be(1);
        }

        [Fact]
        public async Task ClosedBootstrap_StaysClosed_EvenAfterAdministratorIsDeleted()
        {
            await using (var context = NewContext())
            {
                await NewService(context).CreateFirstAdministratorAsync("admin", GoodPassword, GoodPassword, "cli");
                context.AppUsers.RemoveRange(context.AppUsers);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                var service = NewService(context);
                (await service.IsBootstrapOpenAsync()).Should().BeFalse("zamknięcie jest trwałe (SystemState)");
                (await service.CreateFirstAdministratorAsync("admin2", GoodPassword, GoodPassword, "web"))
                    .Outcome.Should().Be(BootstrapOutcome.Closed);
            }
        }

        [Fact]
        public async Task ExistingAdministratorWithoutFlag_ClosesBootstrap()
        {
            await using var context = NewContext();
            context.AppUsers.Add(new AppUser
            {
                UserName = "legacy",
                NormalizedUserName = "LEGACY",
                RoleId = Role.AdministratorId,
            });
            await context.SaveChangesAsync();

            (await NewService(context).IsBootstrapOpenAsync()).Should().BeFalse();
        }

        [Fact]
        public async Task ExistingRegularUser_DoesNotCloseBootstrap()
        {
            await using var context = NewContext();
            context.AppUsers.Add(new AppUser { UserName = "jan", NormalizedUserName = "JAN" });
            await context.SaveChangesAsync();

            (await NewService(context).IsBootstrapOpenAsync()).Should().BeTrue();
        }

        [Theory]
        [InlineData("admin", GoodPassword, "Zielony-Most-Nad-Wisla8")]
        [InlineData("admin", "krotkie", "krotkie")]
        [InlineData("admin", "password1234", "password1234")]
        [InlineData("", GoodPassword, GoodPassword)]
        [InlineData("ad min", GoodPassword, GoodPassword)]
        [InlineData("admin\u0007", GoodPassword, GoodPassword)]
        public async Task InvalidInput_IsRejected_AndBootstrapStaysOpen(string login, string password, string confirm)
        {
            await using var context = NewContext();
            var service = NewService(context);

            var result = await service.CreateFirstAdministratorAsync(login, password, confirm, "web");

            result.Outcome.Should().Be(BootstrapOutcome.Invalid);
            result.Errors.Should().NotBeEmpty();
            result.Errors.Should().NotContain(e => e.Contains(password));
            (await context.AppUsers.CountAsync()).Should().Be(0);
            (await service.IsBootstrapOpenAsync()).Should().BeTrue();
        }

        [Fact]
        public async Task Create_InvalidatesBootstrapToken()
        {
            string token = tokenStore.Generate();
            await using var context = NewContext();

            await NewService(context).CreateFirstAdministratorAsync("admin", GoodPassword, GoodPassword, "web");

            tokenStore.Validate(token).Should().BeFalse();
            File.Exists(tokenStore.FilePath).Should().BeFalse();
        }

        [Fact]
        public async Task ConcurrentCreates_ProduceExactlyOneAdministrator()
        {
            var attempts = Enumerable.Range(0, 5).Select(async i =>
            {
                await using var context = NewContext();
                return await NewService(context).CreateFirstAdministratorAsync($"admin{i}", GoodPassword, GoodPassword, "web");
            }).ToList();

            var results = await Task.WhenAll(attempts);

            results.Count(r => r.Succeeded).Should().Be(1);
            await using var check = NewContext();
            (await check.AppUsers.CountAsync(u => u.RoleId == Role.AdministratorId)).Should().Be(1);
        }
    }
}
