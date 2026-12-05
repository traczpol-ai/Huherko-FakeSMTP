using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>
    /// O7 (ADR-039): odzyskanie dostępu administratora z wiersza poleceń, gdy żaden administrator nie może się
    /// zalogować (zapomniane hasło, konto wyłączone, zablokowane, zdegradowane). Hasło tylko ze stdin, audyt,
    /// unieważnienie sesji Web konta.
    /// </summary>
    public class AdminRecoveryTests : IDisposable
    {
        private const string NewPassword = "Odzyskane-Haslo-Zielone-2026";
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private async Task<(int code, string output)> Run(string login, string stdin)
        {
            await using var context = world.NewContext();
            var service = new AdminRecoveryService(context, new AppPasswordHasher(), new PasswordPolicy(),
                new WebSessionService(context), world.AuditLogFor());
            var output = new StringWriter();
            int code = await AdminRecoveryCli.RunAsync(service, login, new StringReader(stdin), output, readHiddenLine: null);
            return (code, output.ToString());
        }

        private async Task<LoginResult> Login(string login, string password)
        {
            await using var context = world.NewContext();
            return await new AccountService(context, new AppPasswordHasher(), new PasswordPolicy()).CheckPasswordSignInAsync(login, password);
        }

        [Fact]
        public async Task DisabledLockedAdministrator_WithForgottenPassword_IsRecovered()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            world.UpdateUser(admin.Id, u =>
            {
                u.IsEnabled = false;
                u.LockoutEnd = DateTime.UtcNow.AddHours(1);
                u.FailedLoginCount = 5;
                u.MustChangePassword = true;
            });
            string stampBefore = world.NewContext().AppUsers.Single(u => u.Id == admin.Id).SecurityStamp;
            Guid oldSession;
            await using (var context = world.NewContext())
            {
                oldSession = await new WebSessionService(context).CreateAsync(admin.Id, "10.0.0.5");
            }

            var (code, output) = await Run("ADMIN", NewPassword + "\n" + NewPassword + "\n");

            code.Should().Be(AdminBootstrapCli.ExitOk, output);
            output.Should().NotContain(NewPassword);
            var stored = world.NewContext().AppUsers.Single(u => u.Id == admin.Id);
            stored.IsEnabled.Should().BeTrue();
            stored.LockoutEnd.Should().BeNull();
            stored.FailedLoginCount.Should().Be(0);
            stored.MustChangePassword.Should().BeFalse();
            stored.SecurityStamp.Should().NotBe(stampBefore, "stare cookie i sesje IMAP/POP3 tracą ważność");
            (await Login("admin", NewPassword)).Succeeded.Should().BeTrue();
            await using (var context = world.NewContext())
            {
                (await new WebSessionService(context).ValidateAsync(oldSession, admin.Id)).Should().BeFalse();
            }

            var audit = world.AuditEvents().Single(e => e.Action == AuditActions.UserAdminRecovered);
            audit.Channel.Should().Be(AuditChannels.Cli);
            audit.TargetName.Should().Be("admin");
            var details = JsonDocument.Parse(audit.DetailsJson).RootElement;
            details.GetProperty("created").GetBoolean().Should().BeFalse();
            details.GetProperty("wasDisabled").GetBoolean().Should().BeTrue();
            details.GetProperty("wasLockedOut").GetBoolean().Should().BeTrue();
            details.GetProperty("revokedSessions").GetInt32().Should().Be(1);
            audit.DetailsJson.Should().NotContain(NewPassword);
        }

        [Fact]
        public async Task DemotedAccount_IsPromotedBackToAdministrator()
        {
            var bob = world.CreateUser("bob");

            (await Run("bob", NewPassword + "\n" + NewPassword + "\n")).code.Should().Be(AdminBootstrapCli.ExitOk);

            var stored = world.NewContext().AppUsers.Single(u => u.Id == bob.Id);
            stored.IsAdministrator.Should().BeTrue();
            JsonDocument.Parse(world.AuditEvents().Single(e => e.Action == AuditActions.UserAdminRecovered).DetailsJson)
                .RootElement.GetProperty("previousRole").GetString().Should().Be(Role.UserName);
        }

        [Fact]
        public async Task MissingAccount_IsCreatedAsAdministrator()
        {
            var (code, output) = await Run("rescue", NewPassword + "\n" + NewPassword + "\n");

            code.Should().Be(AdminBootstrapCli.ExitOk);
            output.Should().Contain("Utworzono");
            world.NewContext().AppUsers.Single(u => u.UserName == "rescue").IsAdministrator.Should().BeTrue();
            (await Login("rescue", NewPassword)).Succeeded.Should().BeTrue();
        }

        [Theory]
        [InlineData("admin", "Odzyskane-Haslo-Zielone-2026\nInne-Haslo-Zielone-20266\n")]
        [InlineData("admin", "krotkie\nkrotkie\n")]
        [InlineData("admin", "Odzyskane-Haslo-Zielone-2026\n")]
        [InlineData("bad login", "Odzyskane-Haslo-Zielone-2026\nOdzyskane-Haslo-Zielone-2026\n")]
        public async Task InvalidInput_ChangesNothing(string login, string stdin)
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            world.UpdateUser(admin.Id, u => u.IsEnabled = false);
            string stampBefore = world.NewContext().AppUsers.Single(u => u.Id == admin.Id).SecurityStamp;

            var (code, _) = await Run(login, stdin);

            code.Should().NotBe(AdminBootstrapCli.ExitOk);
            var stored = world.NewContext().AppUsers.Single(u => u.Id == admin.Id);
            stored.IsEnabled.Should().BeFalse();
            stored.SecurityStamp.Should().Be(stampBefore);
            world.AuditEvents().Should().NotContain(e => e.Action == AuditActions.UserAdminRecovered);
        }

        [Fact]
        public void CommandLineParser_AcceptsRecoveryArguments_ButNoPasswordArgument()
        {
            CommandLineParser.TryParseCommandLine(new[] { "--reset-admin-password", "--admin-user", "admin" }, false).Should().NotBeNull();

            Action withPassword = () => CommandLineParser.TryParseCommandLine(
                new[] { "--reset-admin-password", "--admin-user", "admin", "--admin-password=secret" }, false);
            withPassword.Should().Throw<CommandLineOptionsException>();
        }
    }
}
