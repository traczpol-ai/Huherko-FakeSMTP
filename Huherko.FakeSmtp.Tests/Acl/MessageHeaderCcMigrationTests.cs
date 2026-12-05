using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Migracja <c>AddMessageHeaderCc</c> (etap 7, ADR-024): kolumna pod wyszukiwanie po Cc i jej uzupełnienie dla
    /// istniejących wiadomości z listy <c>cc</c> w <c>MimeMetadata</c> (JSON z System.Text.Json, ze znakami ucieczki).
    /// </summary>
    public class MessageHeaderCcMigrationTests : IDisposable
    {
        private const string PreviousMigration = "20261204073046_AddAccessRules";

        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private async Task MigrateTo(string migration)
        {
            await using var context = NewContext();
            await context.GetService<IMigrator>().MigrateAsync(migration);
        }

        private async Task Insert(Guid id, long uid, string mimeMetadata)
        {
            await using var context = NewContext();
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO Messages (Id, ImapUid, \"From\", \"To\", DeliveredTo, ReceivedDate, Subject, Data, " +
                "AttachmentCount, IsUnread, SecureConnection, HasBareLineFeed, MimeMetadata, AclDataSource, AclDataGaps) " +
                "VALUES ({0}, {1}, 'a@example.com', 'b@example.com', 'b@example.com', '2026-01-01 10:00:00', 'Legacy', {2}, 0, 1, 0, 0, {3}, 1, 0)",
                id.ToString().ToUpperInvariant(), uid, Encoding.UTF8.GetBytes("Subject: x\r\n\r\nBody"), mimeMetadata);
        }

        private async Task<string> HeaderCc(Guid id)
        {
            await using var context = NewContext();
            return context.Messages.AsNoTracking().Where(m => m.Id == id).Select(m => m.HeaderCc).Single();
        }

        private async Task<List<string>> Columns()
        {
            await using var context = NewContext();
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM pragma_table_info('Messages')";
            var result = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) result.Add(reader.GetString(0));
            return result;
        }

        [Fact]
        public async Task Up_BackfillsCcFromMimeMetadata_AndDownDropsColumn()
        {
            await MigrateTo(PreviousMigration);
            var withCc = Guid.NewGuid();
            var withoutCc = Guid.NewGuid();
            var noMetadata = Guid.NewGuid();
            var invalidJson = Guid.NewGuid();

            var metadata = new MimeMetadata();
            metadata.CcRecipients.Add("\"Carol Example\" <Carol@Example.COM>");
            metadata.CcRecipients.Add("Zoë <zoe@example.org>");
            await Insert(withCc, 1, JsonSerializer.Serialize(metadata));
            await Insert(withoutCc, 2, JsonSerializer.Serialize(new MimeMetadata()));
            await Insert(noMetadata, 3, null);
            await Insert(invalidJson, 4, "{not json");

            await MigrateTo(null); // AddMessageHeaderCc i późniejsze (model EF wymaga pełnego schematu)

            (await HeaderCc(withCc)).Should().Be("\"carol example\" <carol@example.com>, zoë <zoe@example.org>");
            (await HeaderCc(withoutCc)).Should().BeNull();
            (await HeaderCc(noMetadata)).Should().BeNull();
            (await HeaderCc(invalidJson)).Should().BeNull();

            await MigrateTo(PreviousMigration);
            (await Columns()).Should().NotContain("HeaderCc");
            await MigrateTo(null); // AddMessageHeaderCc i późniejsze (model EF wymaga pełnego schematu)
            (await Columns()).Should().Contain("HeaderCc");
        }
    }
}
