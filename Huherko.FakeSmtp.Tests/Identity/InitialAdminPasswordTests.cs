using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>ADR-097: the first administrator with a generated one-time password in a file.</summary>
    public sealed class InitialAdminPasswordTests : IDisposable
    {
        private const string OwnPassword = AdminBootstrapServiceTests.GoodPassword;

        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-initial-" + Guid.NewGuid().ToString("N"));
        private readonly AppPasswordHasher hasher = new AppPasswordHasher();
        private readonly InitialAdminPasswordFile file;
        private readonly BootstrapTokenStore tokens;

        public InitialAdminPasswordTests()
        {
            file = new InitialAdminPasswordFile(Path.Combine(dir, InitialAdminPasswordFile.DefaultFileName), hasher);
            tokens = new BootstrapTokenStore(Path.Combine(dir, BootstrapTokenStore.DefaultFileName));
        }

        public void Dispose()
        {
            db.Dispose();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private AdminBootstrapService Bootstrap(FakeSmtpDbContext context) =>
            new AdminBootstrapService(context, hasher, new PasswordPolicy(), tokens, passwordFile: file);

        private string SavedPassword() => File.ReadAllText(file.FilePath).Trim();

        private async Task StartServer(bool createAdministrator)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => NewContext());
            services.AddScoped<IAdminBootstrapService>(sp => Bootstrap(sp.GetRequiredService<FakeSmtpDbContext>()));
            await using ServiceProvider provider = services.BuildServiceProvider();
            var options = Substitute.For<IOptionsMonitor<ServerOptions>>();
            options.CurrentValue.Returns(new ServerOptions { CreateInitialAdministrator = createAdministrator });
            await new BootstrapTokenInitializer(provider.GetRequiredService<IServiceScopeFactory>(), tokens, file, options)
                .StartAsync(CancellationToken.None);
        }

        [Fact]
        public async Task Start_WithTheOption_CreatesAdminWhoMustChangeThePassword()
        {
            await StartServer(createAdministrator: true);

            await using var context = NewContext();
            AppUser admin = await context.AppUsers.SingleAsync();
            admin.UserName.Should().Be("admin");
            admin.IsAdministrator.Should().BeTrue();
            admin.MustChangePassword.Should().BeTrue();
            hasher.VerifyPassword(admin, SavedPassword()).Should().Be(PasswordCheckResult.Success);
            (await Bootstrap(context).IsBootstrapOpenAsync()).Should().BeFalse();
            File.Exists(tokens.FilePath).Should().BeFalse();
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(file.FilePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        [Fact]
        public async Task Start_WithoutTheOption_CreatesOnlyTheToken()
        {
            await StartServer(createAdministrator: false);

            await using var context = NewContext();
            (await context.AppUsers.CountAsync()).Should().Be(0);
            File.Exists(file.FilePath).Should().BeFalse();
            File.Exists(tokens.FilePath).Should().BeTrue();
        }

        [Fact]
        public async Task Restart_KeepsTheAccountAndThePassword()
        {
            await StartServer(createAdministrator: true);
            string password = SavedPassword();

            await StartServer(createAdministrator: true);

            SavedPassword().Should().Be(password);
            await using var context = NewContext();
            hasher.VerifyPassword(await context.AppUsers.SingleAsync(), password).Should().Be(PasswordCheckResult.Success);
        }

        [Fact]
        public async Task Start_WithAnExistingAdministrator_ChangesNothing()
        {
            await using (var context = NewContext())
            {
                await Bootstrap(context).CreateFirstAdministratorAsync("owner", OwnPassword, OwnPassword, "cli");
            }

            await StartServer(createAdministrator: true);

            await using var after = NewContext();
            AppUser owner = await after.AppUsers.SingleAsync();
            owner.UserName.Should().Be("owner");
            owner.MustChangePassword.Should().BeFalse();
            hasher.VerifyPassword(owner, OwnPassword).Should().Be(PasswordCheckResult.Success);
            File.Exists(file.FilePath).Should().BeFalse();
        }

        [Fact]
        public async Task Start_WhenTheFileCannotBeSaved_CreatesNoAccount()
        {
            Directory.CreateDirectory(file.FilePath); // a directory of that name: writing the file fails

            await StartServer(createAdministrator: true);

            await using var context = NewContext();
            (await context.AppUsers.CountAsync()).Should().Be(0, "nobody would know the password");
            tokens.IsActive.Should().BeTrue("the setup page stays as the other way");
        }

        [Fact]
        public async Task ChangingThePassword_DeletesTheFile()
        {
            await StartServer(createAdministrator: true);
            await using var context = NewContext();
            Guid id = (await context.AppUsers.SingleAsync()).Id;
            var accounts = new AccountService(context, hasher, new PasswordPolicy(), initialPasswordFile: file);

            (await accounts.ChangePasswordAsync(id, "wrong", OwnPassword, OwnPassword)).Succeeded.Should().BeFalse();
            File.Exists(file.FilePath).Should().BeTrue();

            (await accounts.ChangePasswordAsync(id, SavedPassword(), OwnPassword, OwnPassword)).Succeeded.Should().BeTrue();
            File.Exists(file.FilePath).Should().BeFalse();
        }

        [Fact]
        public async Task Start_DeletesAFileWhosePasswordNoLongerWorks()
        {
            await StartServer(createAdministrator: true);
            await using (var context = NewContext())
            {
                AppUser admin = await context.AppUsers.SingleAsync();
                hasher.SetPassword(admin, OwnPassword); // for example reset by another administrator
                await context.SaveChangesAsync();
            }

            await StartServer(createAdministrator: true);

            File.Exists(file.FilePath).Should().BeFalse();
        }

        [Fact]
        public async Task Cli_GeneratesThePassword_NamesTheFile_AndNeverPrintsThePassword()
        {
            await using var context = NewContext();
            var output = new StringWriter();
            Task<int> Run() => AdminBootstrapCli.RunAsync(Bootstrap(context), "admin", new StringReader(string.Empty), output, null, generateInto: file);

            (await Run()).Should().Be(AdminBootstrapCli.ExitOk);
            string password = SavedPassword();
            output.ToString().Should().Contain(file.FilePath).And.NotContain(password);

            (await Run()).Should().Be(AdminBootstrapCli.ExitClosed);
            SavedPassword().Should().Be(password);
        }

        [Fact]
        public void GeneratedPasswords_MeetThePolicy_AndDiffer()
        {
            var policy = new PasswordPolicy();
            string first = InitialAdminPasswordFile.GeneratePassword(policy, "admin");
            first.Should().HaveLength(InitialAdminPasswordFile.GeneratedLength);
            policy.Validate(first, "admin").Should().BeEmpty();
            InitialAdminPasswordFile.GeneratePassword(policy, "admin").Should().NotBe(first);
        }
    }
}
