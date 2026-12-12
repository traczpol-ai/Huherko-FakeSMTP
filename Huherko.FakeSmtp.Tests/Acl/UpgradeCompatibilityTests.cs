using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 12 (wymaganie 18/27): baza z wersji sprzed etapów wielu użytkowników (ostatnia migracja: reguły relay) przechodzi
    /// wszystkie nowe migracje bez utraty wiadomości, a ostatnie migracje można cofnąć i zastosować ponownie.
    /// </summary>
    public class UpgradeCompatibilityTests : IDisposable
    {
        private const string BeforeMultiUserStages = "20261206193015_AddRelayRules";
        private const string AfterRelayExpressions = "20261211170000_AddRelayConditionExpression";

        private readonly SqliteInMemory db = new();

        public void Dispose() => db.Dispose();

        private async Task MigrateTo(string migration)
        {
            await using var context = new FakeSmtpDbContext(db.ContextOptions);
            await context.GetService<IMigrator>().MigrateAsync(migration);
        }

        private async Task InsertLegacyMessage(Guid id, string subject)
        {
            await using var context = new FakeSmtpDbContext(db.ContextOptions);
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO Messages (Id, ImapUid, \"From\", \"To\", DeliveredTo, ReceivedDate, Subject, Data, AttachmentCount, IsUnread, SecureConnection, HasBareLineFeed) " +
                "VALUES ({0}, 1, 'sender@example.com', 'a@one.example', 'a@one.example', '2026-01-01 10:00:00', {1}, {2}, 0, 1, 0, 0)",
                id.ToString().ToUpperInvariant(), subject, Encoding.UTF8.GetBytes("From: sender@example.com\r\nSubject: " + subject + "\r\n\r\nBody\r\n"));
        }

        [Fact]
        public async Task ExistingMessages_SurviveAllNewMigrations_AndStartWithoutPerUserState()
        {
            await MigrateTo(BeforeMultiUserStages);
            var id = Guid.NewGuid();
            await InsertLegacyMessage(id, "Legacy subject");

            await MigrateTo(null);

            await using var context = new FakeSmtpDbContext(db.ContextOptions);
            var message = await context.Messages.SingleAsync(m => m.Id == id);
            message.Subject.Should().Be("Legacy subject");
            message.IsUnread.Should().BeTrue("globalny stan sprzed zmian pozostaje punktem wyjścia dla każdego użytkownika");
            (await context.UserMessageStates.CountAsync()).Should().Be(0);
            (await context.UserMessageFolders.CountAsync()).Should().Be(0);
            (await context.MessageAccessGrants.CountAsync()).Should().Be(0);
            (await context.UserExternalIdentities.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task SingleTenantEntraConfiguration_IsCopiedToTheTenantList_AndLinksKeepWorking()
        {
            await MigrateTo("20261211220000_AddExportJobs");
            await using (var context = new FakeSmtpDbContext(db.ContextOptions))
            {
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO EntraSettings (Id, IsEnabled, TenantId, ClientId, Scopes, RedirectUri, LocalLoginEnabled, UpdatedAt) " +
                    "VALUES (1, 1, '11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', 'openid profile', 'https://mail.example/api/account/entra/callback', 0, '2026-12-01 10:00:00')");
            }

            await MigrateTo(null);

            await using var after = new FakeSmtpDbContext(db.ContextOptions);
            var tenant = await after.EntraTenants.SingleAsync();
            tenant.Name.Should().Be("Default");
            tenant.TenantId.Should().Be("11111111-1111-1111-1111-111111111111");
            tenant.ClientId.Should().Be("22222222-2222-2222-2222-222222222222");
            tenant.Scopes.Should().Be("openid profile");
            tenant.RedirectUri.Should().Be("https://mail.example/api/account/entra/callback");
            tenant.IsEnabled.Should().BeTrue();
            tenant.Id.Should().NotBe(Guid.Empty);
            (await after.EntraSettings.SingleAsync()).LocalLoginEnabled.Should().BeFalse("wspólna flaga zostaje w ustawieniach");
        }

        [Fact]
        public async Task EmptyEntraSettings_ProduceNoTenant()
        {
            await MigrateTo("20261211220000_AddExportJobs");
            await using (var context = new FakeSmtpDbContext(db.ContextOptions))
            {
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO EntraSettings (Id, IsEnabled, TenantId, ClientId, Scopes, RedirectUri, LocalLoginEnabled, UpdatedAt) " +
                    "VALUES (1, 0, NULL, NULL, 'openid profile email', NULL, 1, '2026-12-01 10:00:00')");
            }

            await MigrateTo(null);

            await using var after = new FakeSmtpDbContext(db.ContextOptions);
            (await after.EntraTenants.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task LatestMigrations_CanBeRolledBack_WithoutLosingMessages_AndAppliedAgain()
        {
            await MigrateTo(BeforeMultiUserStages);
            var id = Guid.NewGuid();
            await InsertLegacyMessage(id, "Keep me");
            await MigrateTo(null);

            await MigrateTo(AfterRelayExpressions);
            await using (var context = new FakeSmtpDbContext(db.ContextOptions))
            {
                (await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Messages WHERE Id = {0}", id.ToString().ToUpperInvariant()).SingleAsync())
                    .Should().Be(1);
                (await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name IN ('EntraSettings','EntraTenants','UserExternalIdentities','UserMailRules','MessageAccessGrants')").SingleAsync())
                    .Should().Be(0, "wycofanie usuwa wyłącznie tabele nowych etapów");
            }

            await MigrateTo(null);
            await using var after = new FakeSmtpDbContext(db.ContextOptions);
            (await after.Messages.CountAsync(m => m.Id == id)).Should().Be(1);
        }
    }
}
