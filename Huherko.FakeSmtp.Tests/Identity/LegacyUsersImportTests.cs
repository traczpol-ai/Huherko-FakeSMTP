using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>ADR-078: import wpisów przestarzałej listy ServerOptions.Users do kont w bazie.</summary>
    public class LegacyUsersImportTests : IDisposable
    {
        private readonly AclWorld world = new();

        public void Dispose() => world.Dispose();

        private AdminLegacyUsersController Create(FakeSmtpDbContext db, params UserOptions[] legacy)
        {
            var options = new ServerOptions { Users = legacy };
            return new AdminLegacyUsersController(db, new TestOptionsMonitor<ServerOptions>(options), new AppPasswordHasher())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
        }

        [Fact]
        public async Task Import_creates_user_accounts_keeps_default_mailbox_and_skips_existing_and_empty_passwords()
        {
            await using var db = new FakeSmtpDbContext(world.ContextOptions);
            var existing = new AppUser { UserName = "bob", NormalizedUserName = AppUser.NormalizeUserName("bob"), RoleId = Role.UserId };
            new AppPasswordHasher().SetPassword(existing, "Existing-Pass-2026");
            db.AppUsers.Add(existing);
            await db.SaveChangesAsync();

            var controller = Create(db,
                new UserOptions { Username = "alice", Password = "alice-legacy-1", DefaultMailbox = "Sales" },
                new UserOptions { Username = "BOB", Password = "other" },
                new UserOptions { Username = "nopass", Password = "" });

            var status = await controller.Status();
            status.Importable.Should().Equal("alice");
            status.AlreadyAccounts.Should().Equal("BOB");
            status.WithoutPassword.Should().Equal("nopass");

            var result = await controller.Import();
            result.Imported.Should().Equal("alice");

            await using var check = new FakeSmtpDbContext(world.ContextOptions);
            AppUser alice = await check.AppUsers.SingleAsync(u => u.NormalizedUserName == "ALICE");
            alice.RoleId.Should().Be(Role.UserId);
            alice.DefaultMailbox.Should().Be("Sales");
            alice.MustChangePassword.Should().BeFalse();
            alice.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain("alice-legacy-1");
            new AppPasswordHasher().VerifyPassword(alice, "alice-legacy-1").Should().NotBe(PasswordCheckResult.Failed);

            (await controller.Status()).Importable.Should().BeEmpty();
        }
    }
}
