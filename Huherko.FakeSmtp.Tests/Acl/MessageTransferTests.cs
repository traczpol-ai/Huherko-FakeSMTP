using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using MimeKit;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-061: konwersja .msg, import .eml/.msg z jawnymi dostępami i eksport .eml/.msg.</summary>
    public class MessageTransferTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;
        private AppUser carol;
        private AppUser admin;

        public void Dispose() => world.Dispose();

        private void Seed()
        {
            // Bob ma regułę po adresie odbiorcy, który występuje w importowanych wiadomościach: import nie może mu ich pokazać.
            alice = world.CreateUser("alice");
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "team@example.com"));
            carol = world.CreateUser("carol");
            admin = world.CreateUser("admin", Role.AdministratorId);
            world.EnsureMailbox("Default");
        }

        private static MimeMessage Mime(string subject, string body = "Hello body", bool attachment = false, bool html = false)
        {
            var mime = new MimeMessage();
            mime.From.Add(new MailboxAddress("Jan Kowalski", "jan@firma.example"));
            mime.To.Add(new MailboxAddress("Team", "team@example.com"));
            mime.Cc.Add(new MailboxAddress("Kopia", "cc@example.com"));
            mime.Subject = subject;
            mime.Date = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
            mime.MessageId = "original-id@firma.example";
            var builder = new BodyBuilder { TextBody = body };
            if (html)
            {
                builder.HtmlBody = "<html><body><b>" + body + "</b></body></html>";
            }

            if (attachment)
            {
                builder.Attachments.Add("report.txt", Encoding.UTF8.GetBytes("attachment-content"), new ContentType("text", "plain"));
            }

            mime.Body = builder.ToMessageBody();
            return mime;
        }

        private static byte[] Bytes(MimeMessage mime)
        {
            using var stream = new MemoryStream();
            mime.WriteTo(stream);
            return stream.ToArray();
        }

        private static MimeMessage Parse(byte[] data)
        {
            using var stream = new MemoryStream(data);
            return MimeMessage.Load(stream);
        }

        private Task<ImportFileResult> Import(AppUser importer, string fileName, byte[] data, Guid[] users = null, long[] groups = null, string folder = null) =>
            ImportAs(importer, fileName, data, new ImportOptions { UserIds = users ?? Array.Empty<Guid>(), GroupIds = groups ?? Array.Empty<long>(), Folder = folder });

        private async Task<ImportFileResult> ImportAs(AppUser importer, string fileName, byte[] data, ImportOptions options)
        {
            var principal = await new Huherko.FakeSmtp.Server.Acl.MessageAccessService(world.NewContext()).GetPrincipalAsync(importer.Id);
            return await world.ImportService().ImportAsync(principal, fileName, data, options);
        }

        private async Task<bool> CanSee(AppUser user, Guid id)
        {
            var controller = world.MessagesControllerFor(user);
            try
            {
                await controller.DownloadMessage(id);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
        }

        [Fact]
        public void Msg_RoundTrip_KeepsSubjectAddressesBodiesAndAttachments()
        {
            var original = Mime("Faktura 2026 ąęł", "Treść z polskimi znakami ąęłóż", attachment: true, html: true);
            byte[] msg = MsgConverter.FromMime(original);

            MsgConverter.IsMsg(msg).Should().BeTrue("plik .msg to kontener OLE");
            var back = MsgConverter.ToMime(msg);

            back.Subject.Should().Be("Faktura 2026 ąęł");
            back.From.Mailboxes.Single().Address.Should().Be("jan@firma.example");
            back.From.Mailboxes.Single().Name.Should().Be("Jan Kowalski");
            back.To.Mailboxes.Single().Address.Should().Be("team@example.com");
            back.Cc.Mailboxes.Single().Address.Should().Be("cc@example.com");
            back.TextBody.Should().Contain("ąęłóż");
            back.HtmlBody.Should().Contain("<b>");
            back.Date.UtcDateTime.Should().Be(new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc));
            var attachment = back.Attachments.OfType<MimePart>().Single();
            attachment.FileName.Should().Be("report.txt");
            using var content = new MemoryStream();
            attachment.Content.DecodeTo(content);
            Encoding.UTF8.GetString(content.ToArray()).Should().Be("attachment-content");
        }

        [Fact]
        public void Msg_Conversion_RejectsFilesThatAreNotOutlookMessages()
        {
            MsgConverter.IsMsg(Encoding.ASCII.GetBytes("Subject: x\r\n\r\nbody")).Should().BeFalse();
            Action act = () => MsgConverter.ToMime(Encoding.ASCII.GetBytes("not an msg file"));
            act.Should().Throw<MsgFormatException>();
        }

        [Fact]
        public async Task Import_WithoutSelection_IsVisibleOnlyToImporterAndAdministrator()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Tajne")));
            result.Success.Should().BeTrue(result.Error);
            result.Format.Should().Be("eml");

            (await CanSee(alice, result.MessageId.Value)).Should().BeTrue();
            (await CanSee(admin, result.MessageId.Value)).Should().BeTrue();
            (await CanSee(bob, result.MessageId.Value)).Should().BeFalse("reguła po odbiorcy nie obejmuje importu z ograniczonym dostępem");
            (await CanSee(carol, result.MessageId.Value)).Should().BeFalse();
        }

        [Fact]
        public async Task Import_PreservesOriginalContentHeadersAndDate()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Zachowaj", attachment: true)));
            var stored = world.Find(result.MessageId.Value);

            stored.Subject.Should().Be("Zachowaj");
            stored.AttachmentCount.Should().Be(1);
            var mime = Parse(stored.Data);
            mime.MessageId.Should().Be("original-id@firma.example");
            mime.From.Mailboxes.Single().Address.Should().Be("jan@firma.example");
            mime.Cc.Mailboxes.Single().Address.Should().Be("cc@example.com");
            stored.ReceivedDate.ToUniversalTime().Should().Be(new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc), "zachowana data oryginału");
        }

        [Fact]
        public async Task Import_GrantsSelectedUsersAndGroups_AndIgnoresDisabledMembership()
        {
            Seed();
            var dave = world.CreateUser("dave");
            var erin = world.CreateUser("erin");
            long team = await world.CreateUserGroup("team", true, carol.Id);
            long off = await world.CreateUserGroup("off", false, erin.Id);

            var result = await Import(alice, "mail.eml", Bytes(Mime("Dla wybranych")), users: new[] { bob.Id }, groups: new[] { team });
            result.Success.Should().BeTrue(result.Error);
            Guid id = result.MessageId.Value;

            (await CanSee(alice, id)).Should().BeTrue();
            (await CanSee(bob, id)).Should().BeTrue("wskazany użytkownik");
            (await CanSee(carol, id)).Should().BeTrue("członek wskazanej grupy");
            (await CanSee(dave, id)).Should().BeFalse();
            (await CanSee(erin, id)).Should().BeFalse("nie jest w wskazanych grupach");

            var disabled = await Import(alice, "other.eml", Bytes(Mime("Wyłączona")), groups: new[] { off });
            disabled.Success.Should().BeFalse("wyłączona grupa nie może dostać dostępu");
        }

        [Fact]
        public async Task Import_Msg_ConvertsToMessageAndKeepsAttachment()
        {
            Seed();
            byte[] msg = MsgConverter.FromMime(Mime("Z pliku msg", attachment: true));
            var result = await Import(alice, "outlook.msg", msg);
            result.Success.Should().BeTrue(result.Error);
            result.Format.Should().Be("msg");

            var stored = world.Find(result.MessageId.Value);
            stored.Subject.Should().Be("Z pliku msg");
            stored.AttachmentCount.Should().Be(1);
            Parse(stored.Data).To.Mailboxes.Single().Address.Should().Be("team@example.com");
            (await CanSee(bob, result.MessageId.Value)).Should().BeFalse();
        }

        [Fact]
        public async Task Import_RejectsInvalidInput()
        {
            Seed();
            (await Import(alice, "empty.eml", Array.Empty<byte>())).Success.Should().BeFalse();
            (await Import(alice, "virus.exe", Encoding.ASCII.GetBytes("MZ"))).Error.Should().Contain(".eml");
            (await Import(alice, "fake.msg", Bytes(Mime("x")))).Error.Should().Contain("not an Outlook");
            (await Import(alice, "garbage.eml", Encoding.ASCII.GetBytes("hello world, no headers here"))).Success.Should().BeFalse();
            (await Import(alice, "big.eml", new byte[MessageImportService.MaxFileBytes + 1])).Error.Should().Contain("larger");
            (await Import(alice, "mail.eml", Bytes(Mime("x")), users: new[] { Guid.NewGuid() })).Success.Should().BeFalse("nieistniejący użytkownik");
            (await Import(alice, "mail.eml", Bytes(Mime("x")), folder: "Nie ma")).Success.Should().BeFalse("nieistniejący folder");
            var noMailbox = await ImportAs(alice, "mail.eml", Bytes(Mime("x")), new ImportOptions { Mailbox = "Brak" });
            noMailbox.Success.Should().BeFalse();

            using var context = world.NewContext();
            context.Messages.Count().Should().Be(0, "żaden błędny plik nie zostawia wiadomości");
        }

        [Fact]
        public async Task Import_NeverTrustsPathsInFileNames()
        {
            Seed();
            var result = await Import(alice, @"..\..\windows\evil" + "\u0007" + ".eml", Bytes(Mime("Ścieżka")));
            result.Success.Should().BeTrue(result.Error);
            result.FileName.Should().Be("evil.eml");
        }

        [Fact]
        public async Task Import_PlacesMessageInImportersFolder_OthersKeepInbox()
        {
            Seed();
            await world.MailFoldersControllerFor(alice).Create(new Huherko.FakeSmtp.Controllers.MailFoldersController.FolderRequest { Name = "Archiwum importu" });
            var result = await Import(alice, "mail.eml", Bytes(Mime("W folderze")), users: new[] { carol.Id }, folder: "Archiwum importu");
            result.Success.Should().BeTrue(result.Error);

            (await world.FoldersOf(result.MessageId.Value, alice)).Should().Equal("Archiwum importu");
            (await world.FoldersOf(result.MessageId.Value, carol)).Should().Equal(new[] { "Inbox" }, "folder dotyczy tylko importującego");
        }

        [Fact]
        public async Task Import_IsAudited_WithoutContent()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Audyt", body: "SEKRETNA TREŚĆ")));
            var events = world.AuditEvents().Where(e => e.Action == AuditActions.MessageImported).ToList();
            events.Should().ContainSingle();
            events[0].TargetId.Should().Be(result.MessageId.ToString());
            events[0].DetailsJson.Should().Contain("\"format\":\"eml\"").And.NotContain("SEKRETNA");
        }

        [Fact]
        public async Task ImportEndpoint_ReturnsPerFileResults_AndTargetsListNamesOnly()
        {
            Seed();
            var controller = world.TransferControllerFor(alice);
            var targets = await controller.Targets();
            targets.Users.Select(u => u.UserName).Should().Contain(new[] { "bob", "carol" });

            Func<Task> noFiles = async () => (await controller.Import(null, null, null)).Should().BeOfType<BadRequestObjectResult>();
            await noFiles();
        }

        [Fact]
        public async Task Export_Eml_ReturnsOriginalBytes_ForOwnMessageOnly()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Eksport", attachment: true)));
            Guid id = result.MessageId.Value;

            var file = (await world.TransferControllerFor(alice).Export(new MessageTransferController.ExportRequest { Ids = new[] { id }, Format = "eml" }))
                .Should().BeOfType<FileContentResult>().Which;
            file.FileDownloadName.Should().Be("Eksport.eml");
            file.ContentType.Should().Be("message/rfc822");
            file.FileContents.Should().Equal(world.Find(id).Data);

            (await world.TransferControllerFor(bob).Export(new MessageTransferController.ExportRequest { Ids = new[] { id }, Format = "eml" }))
                .Should().BeOfType<NotFoundObjectResult>("bez dostępu eksport zachowuje się jak brak wiadomości");
            (await world.TransferControllerFor(bob).DownloadMsg(id)).Should().BeOfType<NotFoundObjectResult>();
        }

        [Fact]
        public async Task Export_Msg_ProducesReadableOutlookFile_WithAttachment()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Do msg", attachment: true, html: true)));
            var file = (await world.TransferControllerFor(alice).DownloadMsg(result.MessageId.Value)).Should().BeOfType<FileContentResult>().Which;

            file.FileDownloadName.Should().Be("Do msg.msg");
            MsgConverter.IsMsg(file.FileContents).Should().BeTrue();
            var back = MsgConverter.ToMime(file.FileContents);
            back.Subject.Should().Be("Do msg");
            back.Attachments.OfType<MimePart>().Single().FileName.Should().Be("report.txt");
        }

        [Fact]
        public async Task Export_Multiple_ReturnsZip_SkippingMessagesWithoutAccess()
        {
            Seed();
            var first = await Import(alice, "a.eml", Bytes(Mime("Ta sama")));
            var second = await Import(alice, "b.eml", Bytes(Mime("Ta sama")), users: new[] { carol.Id });
            var hidden = await Import(bob, "c.eml", Bytes(Mime("Cudza")));

            var request = new MessageTransferController.ExportRequest { Ids = new[] { first.MessageId.Value, second.MessageId.Value, hidden.MessageId.Value }, Format = "eml" };
            var zip = (await world.TransferControllerFor(alice).Export(request)).Should().BeOfType<FileContentResult>().Which;
            zip.ContentType.Should().Be("application/zip");
            using var archive = new ZipArchive(new MemoryStream(zip.FileContents));
            archive.Entries.Select(e => e.FullName).Should().BeEquivalentTo(new[] { "Ta sama.eml", "Ta sama (2).eml" }, "bez cudzej wiadomości i z unikalnymi nazwami");

            var carolZip = (await world.TransferControllerFor(carol).Export(new MessageTransferController.ExportRequest { Ids = request.Ids, Format = "msg" }))
                .Should().BeOfType<FileContentResult>().Which;
            carolZip.FileDownloadName.Should().Be("Ta sama.msg", "carol widzi tylko jedną z wiadomości");
        }

        [Fact]
        public async Task Export_RejectsBadRequests()
        {
            Seed();
            var controller = world.TransferControllerFor(alice);
            (await controller.Export(null)).Should().BeOfType<BadRequestObjectResult>();
            (await controller.Export(new MessageTransferController.ExportRequest { Ids = new Guid[0] })).Should().BeOfType<BadRequestObjectResult>();
            (await controller.Export(new MessageTransferController.ExportRequest { Ids = new[] { Guid.NewGuid() }, Format = "pst" })).Should().BeOfType<BadRequestObjectResult>();
            (await controller.Export(new MessageTransferController.ExportRequest { Ids = new[] { Guid.NewGuid() } })).Should().BeOfType<NotFoundObjectResult>();
        }

        [Fact]
        public async Task Export_IsAudited()
        {
            Seed();
            var result = await Import(alice, "mail.eml", Bytes(Mime("Audyt eksportu")));
            await world.TransferControllerFor(alice).Export(new MessageTransferController.ExportRequest { Ids = new[] { result.MessageId.Value }, Format = "msg" });
            var export = world.AuditEvents().Single(e => e.Action == AuditActions.MessageExported);
            export.DetailsJson.Should().Contain("\"format\":\"msg\"");
        }
    }
}
