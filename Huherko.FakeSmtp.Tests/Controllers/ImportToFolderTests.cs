using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Controllers
{
    /// <summary>
    /// ADR-049 (pomysł z upstream PR #2104): import .eml do wybranego folderu. Skrzynka i folder muszą istnieć
    /// (inaczej 400, bez tworzenia skrzynki bez folderów jak dawniej), import jest audytowany, a zaimportowana
    /// wiadomość podlega ACL jak każda inna (pola ACL z treści, źródło Imported).
    /// </summary>
    public class ImportToFolderTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly AppUser admin;
        private readonly AppUser alice;

        private const string Eml = "From: shop@example.com\r\nTo: alice@example.com\r\nSubject: Imported order\r\n\r\nbody\r\n";

        public ImportToFolderTests()
        {
            admin = world.CreateUser("admin", Role.AdministratorId);
            // Import ma niezaufaną kopertę (ADR-021), więc reguły odbiorcy go nie obejmują; dostęp daje np. nadawca z nagłówka.
            alice = world.CreateUser("alice", rules: (AccessRuleType.HEADER_FROM, "shop@example.com"));
            world.EnsureMailbox("Default", "Archive");
        }

        public void Dispose() => world.Dispose();

        private async Task<ActionResult<Guid>> Import(string mailbox = "Default", string folder = null, string eml = Eml)
        {
            MessagesController controller = world.MessagesControllerFor(admin);
            controller.HttpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(eml));
            return folder == null ? await controller.ImportMessage(mailbox) : await controller.ImportMessage(mailbox, folder);
        }

        private Message Load(Guid id)
        {
            using var context = world.NewContext();
            return context.Messages.Where(m => m.Id == id).Select(m => new Message
            {
                Id = m.Id,
                IsUnread = m.IsUnread,
                AclDataSource = m.AclDataSource,
                MailboxFolder = new MailboxFolder { Name = m.MailboxFolder.Name },
                Mailbox = new Mailbox { Name = m.Mailbox.Name },
            }).Single();
        }

        /// <summary>ADR-086 (upstream #2102): the folder choice applies to every supported import format, not only EML.</summary>
        [Fact]
        public async Task Import_OutlookMsg_ToSentFolder()
        {
            var mime = MimeKit.MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(Eml)));
            byte[] msg = Huherko.FakeSmtp.Server.Transfer.MsgConverter.FromMime(mime);
            MessagesController controller = world.MessagesControllerFor(admin);
            controller.HttpContext.Request.Body = new MemoryStream(msg);

            Guid id = (await controller.ImportMessage("Default", "Sent")).Result.Should().BeOfType<OkObjectResult>().Which.Value.As<Guid>();

            Message message = Load(id);
            message.MailboxFolder.Name.Should().Be("Sent");
            message.IsUnread.Should().BeFalse();
        }

        [Fact]
        public async Task Import_WithoutFolder_GoesToInbox_Unread()
        {
            Guid id = (await Import()).Result.Should().BeOfType<OkObjectResult>().Which.Value.As<Guid>();

            Message message = Load(id);
            message.MailboxFolder.Name.Should().Be(MailboxFolder.INBOX);
            message.IsUnread.Should().BeTrue();
            message.AclDataSource.Should().Be(MessageAclDataSource.Imported);
        }

        [Theory]
        [InlineData("Sent", "Sent", false)]
        [InlineData("Archive", "Archive", true)]
        [InlineData("inbox", "INBOX", true)]
        public async Task Import_ToExistingFolder(string requested, string expectedFolder, bool expectedUnread)
        {
            Guid id = (await Import(folder: requested)).Result.Should().BeOfType<OkObjectResult>().Which.Value.As<Guid>();

            Message message = Load(id);
            message.MailboxFolder.Name.Should().Be(expectedFolder);
            message.Mailbox.Name.Should().Be("Default");
            message.IsUnread.Should().Be(expectedUnread, "wiadomość w Sent jest od razu przeczytana");

            var audit = world.AuditEvents().Should().ContainSingle(e => e.Action == Huherko.FakeSmtp.Server.Audit.AuditActions.MessageImported).Which;
            audit.DetailsJson.Should().Contain(expectedFolder);
        }

        [Fact]
        public async Task Import_ToMissingFolder_Returns400_AndStoresNothing()
        {
            var result = await Import(folder: "NoSuchFolder");

            result.Result.Should().BeOfType<BadRequestObjectResult>().Which.Value.As<string>().Should().Contain("NoSuchFolder");
            using var context = world.NewContext();
            context.Messages.Should().BeEmpty();
        }

        [Fact]
        public async Task Import_ToMissingMailbox_Returns400_AndDoesNotCreateMailbox()
        {
            var result = await Import(mailbox: "Ghost");

            result.Result.Should().BeOfType<BadRequestObjectResult>();
            using var context = world.NewContext();
            context.Mailboxes.Should().NotContain(m => m.Name == "Ghost");
        }

        [Fact]
        public async Task ImportedMessage_InSentFolder_IsVisibleOnlyWithinAcl()
        {
            Guid forAlice = (await Import(folder: "Sent")).Result.As<OkObjectResult>().Value.As<Guid>();
            Guid forBob = (await Import(folder: "Sent", eml: Eml.Replace("shop@", "other-shop@"))).Result.As<OkObjectResult>().Value.As<Guid>();

            var summaries = await world.MessagesControllerFor(alice).GetSummaries(null, folderName: "Sent", pageSize: 50);

            summaries.Results.Select(s => s.Id).Should().Equal(forAlice);
            summaries.Results.Select(s => s.Id).Should().NotContain(forBob);
        }

        [Fact]
        public void ClientSettings_InvertPreviewInDarkMode_DefaultsToTrue_AndIsConfigurable()
        {
            new ClientSettingsController(Options.Create(new ClientOptions())).Get().InvertPreviewInDarkMode.Should().BeTrue();
            new ClientSettingsController(Options.Create(new ClientOptions { InvertPreviewInDarkMode = false })).Get().InvertPreviewInDarkMode.Should().BeFalse();
        }
    }
}
