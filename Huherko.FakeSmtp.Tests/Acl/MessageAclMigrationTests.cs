using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Migracja <c>AddMessageAclFields</c> (w górę i w dół) i uzupełnianie pól ACL dla wiadomości sprzed etapu 5a
    /// na prawdziwym SQLite (ADR-016, ADR-021).
    /// </summary>
    public class MessageAclMigrationTests : IDisposable
    {
        private const string PreviousMigration = "20261203231800_AddSystemStateBootstrap";
        private const string AclMigration = "20261204070918_AddMessageAclFields";

        private const string Mime =
            "From: Sender Name <Header.Sender@Example.ORG>\r\n" +
            "Message-ID: <legacy-1@example.org>\r\n" +
            "Subject: Legacy\r\n" +
            "\r\n" +
            "Body\r\n";

        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private static string G(Guid id) => id.ToString().ToUpperInvariant();

        /// <summary>
        /// <c>AddMessageAclFields</c> i wszystkie późniejsze migracje: model EF zawiera kolumny z kolejnych etapów
        /// (np. <c>HeaderCc</c> z etapu 7), więc zapytania przez DbContext wymagają pełnego schematu.
        /// </summary>
        private Task MigrateToLatest() => MigrateTo(null);

        private async Task MigrateTo(string migration)
        {
            await using var context = NewContext();
            await context.GetService<IMigrator>().MigrateAsync(migration);
        }

        /// <summary>Wstawia wiadomość tak, jak zapisałaby ją wersja sprzed etapu 5a (tylko stare kolumny).</summary>
        private static async Task InsertLegacyMessage(FakeSmtpDbContext context, Guid id, long imapUid, string from, string to,
            string deliveredTo, Guid? sessionId, string data)
        {
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO Messages (Id, ImapUid, \"From\", \"To\", DeliveredTo, ReceivedDate, Subject, Data, SessionId, " +
                "AttachmentCount, IsUnread, SecureConnection, HasBareLineFeed) " +
                "VALUES ({0}, {1}, {2}, {3}, {4}, '2026-01-01 10:00:00', 'Legacy', {5}, {6}, 0, 1, 0, 0)",
                G(id), imapUid, from, to, deliveredTo, data == null ? null : Encoding.UTF8.GetBytes(data),
                sessionId.HasValue ? G(sessionId.Value) : null);
        }

        private static async Task InsertLegacySession(FakeSmtpDbContext context, Guid id, string clientAddress, string clientName)
        {
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO Sessions (Id, ClientAddress, ClientName, StartDate, NumberOfMessages, SessionErrorType) " +
                "VALUES ({0}, {1}, {2}, '2026-01-01 10:00:00', 1, 0)",
                G(id), clientAddress, clientName);
        }

        private async Task<List<string>> Columns(string table)
        {
            await using var context = NewContext();
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
            var result = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(reader.GetString(0));
            }

            return result;
        }

        [Fact]
        public async Task Up_AddsAclColumnsRecipientTableAndIndexes()
        {
            (await Columns("Messages")).Should().Contain(new[]
            {
                "EnvelopeFrom", "EnvelopeFromDomain", "HeaderFrom", "HeaderFromDomain", "MessageIdHeader", "ClientAddress",
                "ClientAddressBytes", "ClientName", "LocalAddress", "LocalPort", "AuthenticatedUser", "AclDataSource", "AclDataGaps",
            });
            (await Columns("MessageRecipients")).Should().BeEquivalentTo(
                "Id", "MessageId", "Kind", "Address", "NormalizedAddress", "Domain", "IsDelivered");

            await using var context = NewContext();
            List<string> indexes = await context.Database
                .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('Messages', 'MessageRecipients')")
                .ToListAsync();
            indexes.Should().Contain(new[]
            {
                "IX_Messages_EnvelopeFrom", "IX_Messages_EnvelopeFromDomain", "IX_Messages_HeaderFrom", "IX_Messages_HeaderFromDomain",
                "IX_Messages_ClientAddressBytes", "IX_Messages_LocalPort", "IX_Messages_AclDataSource",
                "IX_MessageRecipients_NormalizedAddress_MessageId", "IX_MessageRecipients_Domain_MessageId",
                "IX_MessageRecipients_MessageId_Kind_NormalizedAddress",
            });
        }

        [Fact]
        public async Task Up_OnLegacyDatabase_MarksExistingMessagesPendingAndKeepsUpstreamData()
        {
            await MigrateTo(PreviousMigration);
            var id = Guid.NewGuid();
            await using (var context = NewContext())
            {
                await InsertLegacyMessage(context, id, 1, "s@example.com", "a@one.example", "a@one.example", null, Mime);
            }

            await MigrateToLatest();

            await using (var context = NewContext())
            {
                Message message = await context.Messages.SingleAsync(m => m.Id == id);
                message.AclDataSource.Should().Be(MessageAclDataSource.Pending);
                message.AclDataGaps.Should().Be(MessageAclDataGaps.None);
                message.EnvelopeFrom.Should().BeNull();
                message.From.Should().Be("s@example.com");
                message.To.Should().Be("a@one.example");
                (await context.MessageRecipients.CountAsync()).Should().Be(0);
            }
        }

        [Fact]
        public async Task Backfill_LegacyMessageWithSession_FillsAllAvailableFieldsAndMarksMissingOnes()
        {
            await MigrateTo(PreviousMigration);
            var id = Guid.NewGuid();
            var sessionId = Guid.NewGuid();
            await using (var context = NewContext())
            {
                await InsertLegacySession(context, sessionId, "::ffff:203.0.113.9", "helo.example");
                await InsertLegacyMessage(context, id, 1, "Envelope@Sender.Example", "A@One.Example, b@xn--bcher-kva.example",
                    "A@One.Example", sessionId, Mime);
            }

            await MigrateToLatest();

            await using (var context = NewContext())
            {
                MessageAclBackfillService.Run(context).Should().Be(new MessageAclBackfillResult(1, 0, 1));
            }

            await using (var context = NewContext())
            {
                Message message = await context.Messages.Include(m => m.Recipients).SingleAsync(m => m.Id == id);
                message.AclDataSource.Should().Be(MessageAclDataSource.Backfilled);
                message.EnvelopeFrom.Should().Be("envelope@sender.example");
                message.EnvelopeFromDomain.Should().Be("sender.example");
                message.HeaderFrom.Should().Be("header.sender@example.org");
                message.HeaderFromDomain.Should().Be("example.org");
                message.MessageIdHeader.Should().Be("legacy-1@example.org");
                message.ClientAddress.Should().Be("203.0.113.9");
                message.ClientAddressBytes.Should().Equal(IPAddress.Parse("::ffff:203.0.113.9").GetAddressBytes());
                message.ClientName.Should().Be("helo.example");
                message.LocalPort.Should().BeNull();
                message.AuthenticatedUser.Should().BeNull();
                message.AclDataGaps.Should().Be(MessageAclDataGaps.LocalEndpoint | MessageAclDataGaps.AuthenticatedUser,
                    "lokalny endpoint i SMTP AUTH nigdy nie były zapisywane przed etapem 5a");
                message.Recipients.OrderBy(r => r.NormalizedAddress).Select(r => (r.NormalizedAddress, r.Domain, r.IsDelivered))
                    .Should().Equal(("a@one.example", "one.example", true), ("b@bücher.example", "bücher.example", false));
            }
        }

        [Fact]
        public async Task Backfill_MissingSessionEnvelopeOrMime_MarksGapsExplicitly()
        {
            await MigrateTo(PreviousMigration);
            Guid noSession = Guid.NewGuid(), noEnvelope = Guid.NewGuid(), badMime = Guid.NewGuid(), noSender = Guid.NewGuid();
            await using (var context = NewContext())
            {
                await InsertLegacyMessage(context, noSession, 1, "s@example.com", "a@one.example", "a@one.example", null, Mime);
                await InsertLegacyMessage(context, noEnvelope, 2, null, null, null, null, Mime);
                await InsertLegacyMessage(context, badMime, 3, "s@example.com", "a@one.example", "a@one.example", null, "garbage without headers");
                await InsertLegacyMessage(context, noSender, 4, null, "a@one.example", "a@one.example", null, Mime);
            }

            await MigrateToLatest();
            await using (var context = NewContext())
            {
                MessageAclBackfillService.Run(context, batchSize: 3).Processed.Should().Be(4);
            }

            const MessageAclDataGaps alwaysMissing = MessageAclDataGaps.LocalEndpoint | MessageAclDataGaps.AuthenticatedUser;
            const MessageAclDataGaps noConnection = MessageAclDataGaps.ClientAddress | MessageAclDataGaps.ClientName;

            await using (var context = NewContext())
            {
                var messages = await context.Messages.Include(m => m.Recipients).ToDictionaryAsync(m => m.Id);

                messages[noSession].AclDataGaps.Should().Be(alwaysMissing | noConnection);
                messages[noSession].ClientAddress.Should().BeNull();
                messages[noSession].Recipients.Should().ContainSingle();

                messages[noEnvelope].AclDataGaps.Should().Be(alwaysMissing | noConnection |
                    MessageAclDataGaps.EnvelopeSender | MessageAclDataGaps.EnvelopeRecipients);
                messages[noEnvelope].Recipients.Should().BeEmpty();
                messages[noEnvelope].HeaderFrom.Should().Be("header.sender@example.org");

                messages[badMime].AclDataGaps.Should().Be(alwaysMissing | noConnection | MessageAclDataGaps.HeaderFrom);
                messages[badMime].EnvelopeFrom.Should().Be("s@example.com");

                messages[noSender].AclDataGaps.Should().Be(alwaysMissing | noConnection | MessageAclDataGaps.EnvelopeSender);
                messages[noSender].Recipients.Should().ContainSingle();

                messages.Values.Should().OnlyContain(m => m.AclDataSource == MessageAclDataSource.Backfilled);
            }
        }

        [Fact]
        public async Task Backfill_PerMailboxCopies_GetOwnRecipientRows()
        {
            await MigrateTo(PreviousMigration);
            Guid copyA = Guid.NewGuid(), copyB = Guid.NewGuid();
            await using (var context = NewContext())
            {
                await InsertLegacyMessage(context, copyA, 1, "s@example.com", "a@one.example, b@two.example", "a@one.example", null, Mime);
                await InsertLegacyMessage(context, copyB, 2, "s@example.com", "a@one.example, b@two.example", "b@two.example", null, Mime);
            }

            await MigrateToLatest();
            await using (var context = NewContext())
            {
                MessageAclBackfillService.Run(context);
            }

            await using (var context = NewContext())
            {
                var rows = await context.MessageRecipients.Where(r => r.IsDelivered)
                    .Select(r => new { r.MessageId, r.NormalizedAddress }).ToListAsync();
                rows.Should().BeEquivalentTo(new[]
                {
                    new { MessageId = copyA, NormalizedAddress = "a@one.example" },
                    new { MessageId = copyB, NormalizedAddress = "b@two.example" },
                });
                (await context.MessageRecipients.CountAsync()).Should().Be(4);
            }
        }

        [Fact]
        public async Task Backfill_IsIdempotentAndSkipsLiveMessages()
        {
            await using (var context = NewContext())
            {
                var live = new Message { Id = Guid.NewGuid(), From = "x@example.com", To = "y@example.com" };
                MessageAclDataBuilder.Populate(live, new MessageAclInput
                {
                    Source = MessageAclDataSource.Smtp,
                    EnvelopeKnown = true,
                    EnvelopeFrom = "x@example.com",
                    EnvelopeRecipients = new[] { "y@example.com" },
                    DeliveredTo = new[] { "y@example.com" },
                    Data = Encoding.UTF8.GetBytes(Mime),
                });
                context.Messages.Add(live);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                MessageAclBackfillService.Run(context).Processed.Should().Be(0);
                MessageAclBackfillService.Run(context).Processed.Should().Be(0);
                (await context.Messages.SingleAsync()).AclDataSource.Should().Be(MessageAclDataSource.Smtp);
                (await context.MessageRecipients.CountAsync()).Should().Be(1);
            }
        }

        [Fact]
        public async Task SourceIp_SurvivesSessionTrimming()
        {
            await MigrateTo(PreviousMigration);
            Guid id = Guid.NewGuid(), sessionId = Guid.NewGuid();
            await using (var context = NewContext())
            {
                await InsertLegacySession(context, sessionId, "192.0.2.44", "helo");
                await InsertLegacyMessage(context, id, 1, "s@example.com", "a@one.example", "a@one.example", sessionId, Mime);
            }

            await MigrateToLatest();
            await using (var context = NewContext())
            {
                MessageAclBackfillService.Run(context);
                context.Sessions.RemoveRange(context.Sessions);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                Message message = await context.Messages.Include(m => m.Session).SingleAsync();
                message.Session.Should().BeNull("sesja została przycięta (OnDelete SetNull)");
                message.ClientAddress.Should().Be("192.0.2.44");
                message.ClientName.Should().Be("helo");
            }
        }

        [Fact]
        public async Task ClientAddressBytes_SupportsCidrRangeQueryInSql()
        {
            await using (var context = NewContext())
            {
                foreach (string ip in new[] { "192.0.2.5", "::ffff:192.0.2.200", "192.0.3.1", "198.51.100.1", "2001:db8::1" })
                {
                    var message = new Message { Id = Guid.NewGuid() };
                    MessageAclDataBuilder.Populate(message, new MessageAclInput
                    {
                        Source = MessageAclDataSource.Smtp,
                        ConnectionKnown = true,
                        ClientAddress = IPAddress.Parse(ip),
                    });
                    context.Messages.Add(message);
                }

                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                byte[] start = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.0"));
                byte[] end = AclAddressNormalizer.IpToBytes(IPAddress.Parse("192.0.2.255"));
                List<string> inRange = await context.Database
                    .SqlQueryRaw<string>("SELECT ClientAddress AS Value FROM Messages WHERE ClientAddressBytes BETWEEN {0} AND {1}", start, end)
                    .ToListAsync();

                inRange.Should().BeEquivalentTo("192.0.2.5", "192.0.2.200");
            }
        }

        [Fact]
        public async Task DeletingMessage_CascadesToRecipients()
        {
            Guid id = Guid.NewGuid();
            await using (var context = NewContext())
            {
                var message = new Message { Id = id };
                MessageAclDataBuilder.Populate(message, new MessageAclInput
                {
                    Source = MessageAclDataSource.Smtp,
                    EnvelopeKnown = true,
                    EnvelopeRecipients = new[] { "a@one.example", "b@two.example" },
                });
                context.Messages.Add(message);
                await context.SaveChangesAsync();
            }

            await using (var context = NewContext())
            {
                await context.Database.ExecuteSqlRawAsync("DELETE FROM Messages");
                (await context.MessageRecipients.CountAsync()).Should().Be(0);
            }
        }

        [Fact]
        public async Task Down_RemovesAclSchemaKeepsMessages_AndUpAgainAllowsBackfill()
        {
            Guid id = Guid.NewGuid();
            await using (var context = NewContext())
            {
                var message = new Message { Id = id, From = "s@example.com", To = "a@one.example", DeliveredTo = "a@one.example", Data = Encoding.UTF8.GetBytes(Mime) };
                MessageAclDataBuilder.Populate(message, new MessageAclInput
                {
                    Source = MessageAclDataSource.Smtp,
                    EnvelopeKnown = true,
                    EnvelopeFrom = "s@example.com",
                    EnvelopeRecipients = new[] { "a@one.example" },
                    DeliveredTo = new[] { "a@one.example" },
                    Data = message.Data,
                });
                context.Messages.Add(message);
                await context.SaveChangesAsync();
            }

            await MigrateTo(PreviousMigration);

            (await Columns("Messages")).Should().NotContain(new[] { "EnvelopeFrom", "AclDataSource", "ClientAddressBytes", "LocalPort" });
            (await Columns("MessageRecipients")).Should().BeEmpty("tabela została usunięta w Down");
            await using (var context = NewContext())
            {
                (await context.Database.GetAppliedMigrationsAsync()).Last().Should().Be(PreviousMigration);
                (await context.Database.SqlQueryRaw<string>("SELECT \"From\" AS Value FROM Messages").ToListAsync())
                    .Should().Equal("s@example.com");
                await context.Database.MigrateAsync();
            }

            await using (var context = NewContext())
            {
                (await context.Messages.SingleAsync()).AclDataSource.Should().Be(MessageAclDataSource.Pending);
                MessageAclBackfillService.Run(context).Processed.Should().Be(1);
            }

            await using (var context = NewContext())
            {
                Message message = await context.Messages.Include(m => m.Recipients).SingleAsync();
                message.EnvelopeFrom.Should().Be("s@example.com");
                message.HeaderFrom.Should().Be("header.sender@example.org");
                message.Recipients.Should().ContainSingle().Which.IsDelivered.Should().BeTrue();
                (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            }
        }
    }
}
