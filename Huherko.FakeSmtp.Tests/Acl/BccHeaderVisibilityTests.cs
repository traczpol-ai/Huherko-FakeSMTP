using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MimeKit;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Huherko.FakeSmtp.Tests.TestHelpers;
using MemoryMessageBuilder = Rnwood.SmtpServer.MemoryMessageBuilder;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// ADR-091: a <c>Bcc</c> header left in the message by the sender. Only accounts that may see all recipients (administrators, and
    /// Users to whom an administrator gave the permission) get it, on every channel; the stored message does not change.
    /// </summary>
    public class BccHeaderVisibilityTests : IDisposable
    {
        private const string Password = "Bcc-Header-Password-2026";
        private const string Bcc = "Bcc: Carol <carol@hidden.example>,\r\n\tdan@hidden.example\r\nResent-Bcc: carol@hidden.example\r\n";

        private readonly ImapAclHarness imap = new();
        private readonly string exportDir = Path.Combine(Path.GetTempPath(), "fakesmtp-bcc-" + Guid.NewGuid().ToString("N"));
        private readonly AppUser alice;
        private readonly AppUser trusted;
        private readonly AppUser admin;
        private Guid id;

        public BccHeaderVisibilityTests()
        {
            alice = World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            trusted = World.CreateUser("trusted", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            admin = World.CreateUser("admin", Role.AdministratorId);
            foreach (AppUser user in new[] { alice, trusted, admin })
            {
                World.SetPassword(user.Id, Password);
            }

            int formats = (int)(ExportFormats.Eml | ExportFormats.Msg | ExportFormats.Csv | ExportFormats.Pst);
            World.UpdateUser(alice.Id, u => u.ExportFormats = formats);
            World.UpdateUser(trusted.Id, u => { u.ExportFormats = formats; u.CanViewAllRecipients = true; });
        }

        private AclWorld World => imap.World;

        public void Dispose()
        {
            imap.Dispose();
            if (Directory.Exists(exportDir))
            {
                Directory.Delete(exportDir, true);
            }
        }

        private async Task Seed() => id = await World.AddMessage(new TestMessageSpec
        {
            Subject = "with bcc",
            Recipients = new[] { "alice@example.com", "carol@hidden.example" },
            HeaderTo = new[] { "alice@example.com" },
            ExtraHeaders = Bcc,
        });

        private AppUser Reader(string name) => name switch { "alice" => alice, "trusted" => trusted, _ => admin };

        // ---------------- the byte filter ----------------

        [Theory]
        [InlineData("Subject: x\r\nBcc: a@h.example\r\nTo: b@x.example\r\n\r\nbody", "Subject: x\r\nTo: b@x.example\r\n\r\nbody")]
        [InlineData("BCC: a@h.example\r\nSubject: x\r\n\r\nbody", "Subject: x\r\n\r\nbody")]
        [InlineData("Subject: x\nbcc: a@h.example,\n b@h.example\n\tc@h.example\nTo: b@x.example\n\nbody", "Subject: x\nTo: b@x.example\n\nbody")]
        [InlineData("Resent-Bcc: a@h.example\r\nSubject: x\r\n\r\nbody", "Subject: x\r\n\r\nbody")]
        [InlineData("Bcc : a@h.example\r\nSubject: x\r\n\r\nbody", "Subject: x\r\n\r\nbody")]
        [InlineData("\uFEFFBcc: a@h.example\r\nSubject: x\r\n\r\nbody", "Subject: x\r\n\r\nbody")]
        [InlineData("Bcc: a@h.example\r\nBcc: b@h.example\r\nSubject: x\r\n\r\nbody", "Subject: x\r\n\r\nbody")]
        [InlineData("Subject: x\r\nBcc: a@h.example", "Subject: x\r\n")]
        [InlineData("Bcc: a@h.example\r\n\r\n", "\r\n")]
        [InlineData("Bcc:\r\n\r\nbody", "\r\nbody")]
        public void Filter_RemovesTheHeaderAndItsContinuation(string source, string expected)
        {
            byte[] data = Encoding.UTF8.GetBytes(source);

            Encoding.UTF8.GetString(HiddenRecipientHeaders.Remove(data)).Should().Be(expected);
            HiddenRecipientHeaders.Length(data).Should().Be(data.Length - Encoding.UTF8.GetByteCount(expected));
            using var stream = new MemoryStream(HiddenRecipientHeaders.Remove(data));
            if (stream.Length > 2)
            {
                MimeMessage.Load(stream).Headers.Should().NotContain(h => h.Id == HeaderId.Bcc || h.Id == HeaderId.ResentBcc);
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("Subject: x\r\n\r\nBcc: a@h.example\r\n")]                                // text of the message
        [InlineData("Subject: Bcc: a@h.example\r\n Bcc: b@h.example\r\n\r\nbody")]             // continuation of another header
        [InlineData("X-Bcc: a@h.example\r\nBcc-Count: 1\r\n\r\nbody")]                         // other headers
        [InlineData("Content-Type: message/rfc822\r\n\r\nBcc: a@h.example\r\nSubject: x\r\n\r\ny")] // the attached message
        [InlineData("no headers at all")]
        public void Filter_LeavesEverythingElseAlone(string source)
        {
            byte[] data = Encoding.UTF8.GetBytes(source);

            HiddenRecipientHeaders.Remove(data).Should().BeSameAs(data);
            HiddenRecipientHeaders.Length(data).Should().Be(0);
        }

        [Fact]
        public void Filter_HandlesNull()
        {
            HiddenRecipientHeaders.Remove(null).Should().BeNull();
            HiddenRecipientHeaders.Length(null).Should().Be(0);
            HiddenRecipientHeaders.ForPrincipal(Encoding.ASCII.GetBytes("Bcc: a@h.example\r\n\r\n"), null).Should().Equal((byte)'\r', (byte)'\n');
        }

        // ---------------- web and API ----------------

        [Theory]
        [InlineData("alice", false)]
        [InlineData("trusted", true)]
        [InlineData("admin", true)]
        public async Task Web_ShowsTheHeaderOnlyWithThePermission(string reader, bool visible)
        {
            await Seed();
            AppUser user = Reader(reader);

            var message = await World.MessagesControllerFor(user).GetMessage(id);
            message.Headers.Any(h => h.Name.EndsWith("Bcc", StringComparison.OrdinalIgnoreCase)).Should().Be(visible);
            message.Headers.Should().Contain(h => h.Name == "Subject" && h.Value == "with bcc");

            string raw = await World.MessagesControllerFor(user).GetMessageSourceRaw(id);
            var download = await World.MessagesControllerFor(user).DownloadMessage(id);
            string eml = await new StreamReader(download.FileStream).ReadToEndAsync();
            foreach (string text in new[] { raw, eml })
            {
                text.Contains("hidden.example").Should().Be(visible);
                text.Should().Contain("Body of with bcc");
            }

            Encoding.UTF8.GetString(World.Find(id).Data).Should().StartWith(Bcc, "the stored message does not change");
        }

        [Fact]
        public async Task ReadingAndMarking_DoNotChangeTheStoredMessage()
        {
            await Seed();
            byte[] before = World.Find(id).Data;

            await World.MessagesControllerFor(alice).GetMessage(id);
            await World.MessagesControllerFor(alice).MarkMessageRead(id);

            World.Find(id).Data.Should().Equal(before);
        }

        [Fact]
        public async Task PermissionTakenAway_HidesTheHeaderAtOnce()
        {
            await Seed();
            (await World.MessagesControllerFor(trusted).GetMessageSourceRaw(id)).Should().Contain("carol@hidden.example");

            World.UpdateUser(trusted.Id, u => u.CanViewAllRecipients = false);

            (await World.MessagesControllerFor(trusted).GetMessageSourceRaw(id)).Should().NotContain("hidden.example");
        }

        /// <summary>The source of a message without a header block is its search text, so it needs the same care.</summary>
        [Fact]
        public async Task MessageThatIsNotMime_HidesTheHeaderInTheTextAndInSearch()
        {
            var builder = new MemoryMessageBuilder { From = "s@sender.example", ReceivedDate = DateTime.Now };
            builder.Recipients.Add("alice@example.com");
            await using (Stream stream = await builder.WriteData())
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("To: alice@example.com\r\nBcc: carol@hidden.example\r\nX-Note: visible-word"));
            }

            Message message = await new MessageConverter(new MimeProcessingService()).ConvertAsync(await builder.ToMessage(), new[] { "alice@example.com" });
            message.MimeParseError.Should().NotBeNull("precondition: no empty line, so no header block");
            message.BodyText.Should().Contain("visible-word").And.NotContain("carol");
            message.HiddenHeaderLength.Should().Be("Bcc: carol@hidden.example\r\n".Length);

            using (FakeSmtpDbContext context = World.NewContext())
            {
                message.Mailbox = new Mailbox { Name = "Other" };
                context.Messages.Add(message);
                context.SaveChanges();
            }

            (await World.MessagesControllerFor(alice).GetSummaries("carol", mailboxName: "Other", folderName: null)).RowCount.Should().Be(0);
            (await World.MessagesControllerFor(alice).GetMessageSourceRaw(message.Id)).Should().Contain("visible-word").And.NotContain("carol");
            (await World.MessagesControllerFor(admin).GetMessageSourceRaw(message.Id)).Should().Contain("carol");
        }

        // ---------------- IMAP and POP3 ----------------

        [Theory]
        [InlineData("alice", false)]
        [InlineData("trusted", true)]
        [InlineData("admin", true)]
        public async Task ImapAndPop3_ShowTheHeaderOnlyWithThePermission_AndAnnounceTheExactSize(string reader, bool visible)
        {
            await Seed();
            using var pop3 = new Pop3AclHarness(sharedWorld: World);

            using (var client = imap.Login(reader, Password))
            {
                client.Inbox.Open(FolderAccess.ReadOnly);
                var uids = client.Inbox.Search(SearchQuery.All);
                var summary = client.Inbox.Fetch(uids, MessageSummaryItems.Envelope | MessageSummaryItems.Size | MessageSummaryItems.Headers).Single();
                summary.Envelope.Bcc.Mailboxes.Any().Should().Be(visible);
                summary.Headers.Contains(HeaderId.Bcc).Should().Be(visible);
                using Stream body = client.Inbox.GetStream(uids[0]);
                using var reader2 = new StreamReader(body);
                string source = await reader2.ReadToEndAsync();
                source.Contains("hidden.example").Should().Be(visible);
                summary.Size.Should().Be((uint)(World.Find(id).Data.Length - (visible ? 0 : Bcc.Length)));
            }

            using (var client = pop3.Login(reader, Password))
            {
                using Stream body = client.GetStream(0);
                using var buffer = new MemoryStream();
                await body.CopyToAsync(buffer);
                Encoding.UTF8.GetString(buffer.ToArray()).Contains("hidden.example").Should().Be(visible);
                client.GetMessageHeaders(0).Contains(HeaderId.Bcc).Should().Be(visible);
                client.GetMessageSize(0).Should().Be(World.Find(id).Data.Length - (visible ? 0 : Bcc.Length));
            }
        }

        /// <summary>A mail client keeps what it fetched, so a change of the permission must make it fetch the folder again.</summary>
        [Fact]
        public async Task ChangingThePermission_ChangesUidValidity()
        {
            await Seed();
            uint Validity()
            {
                using var client = imap.Login("alice", Password);
                client.Inbox.Open(FolderAccess.ReadOnly);
                return client.Inbox.UidValidity;
            }

            uint without = Validity();
            Validity().Should().Be(without);
            World.UpdateUser(alice.Id, u => u.CanViewAllRecipients = true);
            Validity().Should().NotBe(without);
        }

        // ---------------- export ----------------

        [Theory]
        [InlineData("eml")]
        [InlineData("msg")]
        [InlineData("pst")]
        [InlineData("csv")]
        public async Task Export_ContainsTheHeaderOnlyWithThePermission(string format)
        {
            await Seed();

            (await ExportContains(alice, format, "hidden.example")).Should().BeFalse();
            (await ExportContains(alice, format, "alice@example.com")).Should().BeTrue("control: the search of the file works");
            (await ExportContains(trusted, format, "hidden.example")).Should().BeTrue();
        }

        private async Task<bool> ExportContains(AppUser user, string format, string text)
        {
            var request = new ExportJobRequest { Format = format, Mode = "selected", MessageIds = new[] { id } };
            if (format == "csv")
            {
                request.Columns = new[] { "subject", "to", "bcc", "relayTo", "relayError", "size" };
            }

            var context = World.NewContext();
            var access = new MessageAccessService(context);
            var store = new ExportFileStore(exportDir);
            var service = new ExportJobService(context, new ExportQueue(), store, World.AuditLogFor(AclWorld.HttpContextFor(user)));
            var created = await service.CreateAsync(user.Id, request);
            created.Outcome.Should().Be(ExportServiceOutcome.Ok, string.Join(";", created.Errors));
            var runner = new ExportRunner(context, access, new MessageExportService(context, access), new UserFolderService(context, access), World.AuditLogFor(),
                store, new TestOptionsMonitor<ServerOptions>(new ServerOptions { ExportMaxMessages = 100, ExportRetentionHours = 1 }));
            await runner.RunAsync(created.Value.Id, CancellationToken.None);
            (await service.GetAsync(user.Id, created.Value.Id)).Status.Should().Be("Completed");

            var file = await service.OpenDownloadAsync(user.Id, created.Value.Id);
            using Stream stream = file.Value.Stream;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return Contents(buffer.ToArray()).Any(c => Contains(c, text));
        }

        /// <summary>The file itself and the entries of a ZIP.</summary>
        private static IEnumerable<byte[]> Contents(byte[] file)
        {
            yield return file;
            if (file.Length > 4 && file[0] == 'P' && file[1] == 'K')
            {
                using var zip = new ZipArchive(new MemoryStream(file));
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    using var content = new MemoryStream();
                    using Stream stream = entry.Open();
                    stream.CopyTo(content);
                    yield return content.ToArray();
                }
            }
        }

        private static bool Contains(byte[] content, string text) =>
            content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0 || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;

        // ---------------- relay error ----------------

        [Fact]
        public async Task RelayErrorThatNamesAHiddenRecipient_IsReplaced()
        {
            await Seed();
            using (FakeSmtpDbContext context = World.NewContext())
            {
                context.Messages.Where(m => m.Id == id).ExecuteUpdate(u => u.SetProperty(m => m.RelayError, "Carol@Hidden.example: refused"));
            }

            (await World.MessagesControllerFor(alice).GetMessage(id)).RelayError.Should().Be(RecipientVisibility.HiddenRelayError);
            (await World.MessagesControllerFor(trusted).GetMessage(id)).RelayError.Should().Be("Carol@Hidden.example: refused");

            using (FakeSmtpDbContext context = World.NewContext())
            {
                context.Messages.Where(m => m.Id == id).ExecuteUpdate(u => u.SetProperty(m => m.RelayError, "alice@example.com: refused"));
            }

            (await World.MessagesControllerFor(alice).GetMessage(id)).RelayError.Should().Be("alice@example.com: refused");
        }

        // ---------------- upgrade ----------------

        [Fact]
        public async Task Upgrade_CountsStoredMessages_AndTranslatesTheRoles()
        {
            using var db = new SqliteInMemory();
            FakeSmtpDbContext NewContext() => new(db.ContextOptions);
            var plain = Guid.NewGuid();
            var hidden = Guid.NewGuid();
            var broken = Guid.NewGuid();
            await using (FakeSmtpDbContext context = NewContext())
            {
                await context.GetService<IMigrator>().MigrateAsync("20261221090000_AddRelayRuleServerCredentials");
                context.Database.SqlQueryRaw<string>("SELECT Description AS Value FROM Roles WHERE Id = 1").Single().Should().StartWith("Pełny");
                long uid = 0;
                foreach ((Guid key, string source, string error) in new[]
                         {
                             (plain, "Subject: x\r\n\r\nbody", null), (hidden, "Bcc: c@h.example\r\nSubject: x\r\n\r\nbody", null),
                             (broken, "Bcc: c@h.example\r\nword", "Malformed MIME message. No headers found"),
                         })
                {
                    await context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO Messages (Id, ImapUid, \"From\", \"To\", DeliveredTo, ReceivedDate, Subject, Data, AttachmentCount, IsUnread, " +
                        "SecureConnection, HasBareLineFeed, MimeMetadata, BodyText, MimeParseError, AclDataSource, AclDataGaps) " +
                        "VALUES ({0}, {1}, 'a@example.com', 'b@example.com', 'b@example.com', '2026-01-01 10:00:00', 'x', {2}, 0, 1, 0, 0, '', {3}, NULLIF({4}, ''), 1, 0)",
                        key.ToString().ToUpperInvariant(), ++uid, Encoding.ASCII.GetBytes(source), source, error ?? "");
                }

                await context.Database.MigrateAsync();
            }

            await using (FakeSmtpDbContext context = NewContext())
            {
                HiddenRecipientHeaders.Backfill(context, batchSize: 2).Should().Be(3);
                HiddenRecipientHeaders.Backfill(context).Should().Be(0);
                context.Messages.Single(m => m.Id == plain).HiddenHeaderLength.Should().Be(0);
                context.Messages.Single(m => m.Id == hidden).HiddenHeaderLength.Should().Be("Bcc: c@h.example\r\n".Length);
                context.Messages.Single(m => m.Id == broken).BodyText.Should().Be("word");
                context.Roles.OrderBy(r => r.Id).Select(r => r.Description).Should().Equal(
                    "Full access to all messages and the configuration", "Access only to messages within the scope of the ACL rules");
                await context.GetService<IMigrator>().MigrateAsync("20261221090000_AddRelayRuleServerCredentials");
                context.Database.SqlQueryRaw<string>("SELECT Description AS Value FROM Roles WHERE Id = 2").Single().Should().StartWith("Dostęp");
            }
        }
    }
}
