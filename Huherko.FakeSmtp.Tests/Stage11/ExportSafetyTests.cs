using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11 (S11-004, S11-010): archive paths and the life of export jobs.</summary>
    public class ExportSafetyTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-stage11-" + Guid.NewGuid().ToString("N"));
        private readonly ExportQueue queue = new();
        private readonly AppUser alice;

        public ExportSafetyTests()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)(ExportFormats.Eml | ExportFormats.Pdf));
        }

        public void Dispose()
        {
            world.Dispose();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        private ExportFileStore Store => new(dir);

        private ExportJobService Service() => new(world.NewContext(), queue, Store, world.AuditLogFor(AclWorld.HttpContextFor(alice)));

        private ExportRunner Runner()
        {
            var context = world.NewContext();
            var access = new MessageAccessService(context);
            return new ExportRunner(context, access, new MessageExportService(context, access), new UserFolderService(context, access), world.AuditLogFor(),
                Store, new TestOptionsMonitor<ServerOptions>(new ServerOptions { ExportMaxMessages = 1000, ExportRetentionHours = 24 }));
        }

        [Theory]
        [InlineData("..", "_/")]
        [InlineData("../..", "_/_/")]
        [InlineData("Projects/../../x", "Projects/_/_/x/")]
        [InlineData("..\\..\\x", "_/_/x/")]
        [InlineData("...", "_/")]
        [InlineData(".. ", "_/")]
        [InlineData("C:", "C_/")]
        [InlineData("/etc", "etc/")]
        [InlineData("nul", "_nul/")]
        [InlineData("COM1.txt", "_COM1.txt/")]
        [InlineData("a\0b", "a_b/")]
        [InlineData("Inbox; Projects", "Inbox_ Projects/")]
        [InlineData("Projekty/Zażółć", "Projekty/Zażółć/")]
        [InlineData("v1.2", "v1.2/")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void ArchiveDirectory_NeverLeavesTheTarget(string folder, string expected) =>
            ArchivePath.Directory(folder).Should().Be(expected);

        [Theory]
        [InlineData("eml")]
        [InlineData("pdf")]
        public async Task FoldersNamedLikeParentDirectories_StayInsideTheArchive(string format)
        {
            Guid id = await world.AddMessage(new TestMessageSpec { Subject = "report", Recipients = new[] { "alice@example.com" } });
            using (var db = world.NewContext())
            {
                // A folder stored by an earlier version; the service refuses such a name now.
                UserFolderResolver.LoadEnsured(db, alice.Id);
                await db.SaveChangesAsync();
                var outer = new UserFolder { UserId = alice.Id, Name = "..", NormalizedName = ".." };
                var inner = new UserFolder { UserId = alice.Id, Name = "..", NormalizedName = "..", Parent = outer };
                db.UserFolders.AddRange(outer, inner);
                await db.SaveChangesAsync();
                db.UserMessageFolders.Add(new UserMessageFolder { UserId = alice.Id, MessageId = id, FolderId = inner.Id });
                await db.SaveChangesAsync();
            }

            var created = await Service().CreateAsync(alice.Id, new ExportJobRequest
            {
                Format = format, Mode = "selected", MessageIds = new[] { id },
                Options = format == "pdf" ? new() { ["pdfMode"] = "zip" } : null,
            });
            await Runner().RunAsync(created.Value.Id, CancellationToken.None);

            var file = await Service().OpenDownloadAsync(alice.Id, created.Value.Id);
            using var zip = new ZipArchive(file.Value.Stream, ZipArchiveMode.Read);
            zip.Entries.Should().ContainSingle();
            zip.Entries[0].FullName.Should().StartWith("_/_/").And.NotContain("..");
        }

        [Theory]
        [InlineData(".")]
        [InlineData("..")]
        [InlineData(" .. ")]
        public async Task FolderNameOfDotsOnly_IsRefused(string name)
        {
            var context = world.NewContext();
            var result = await new UserFolderService(context, new MessageAccessService(context)).CreateAsync(alice.Id, null, name);

            result.Outcome.Should().Be(MailFolderOutcome.Invalid);
        }

        [Theory]
        [InlineData("v1.2")]
        [InlineData(".hidden")]
        public async Task FolderNameWithDots_IsStillAllowed(string name)
        {
            var context = world.NewContext();
            var result = await new UserFolderService(context, new MessageAccessService(context)).CreateAsync(alice.Id, null, name);

            result.Folder.Name.Should().Be(name);
        }

        [Fact]
        public async Task UnexpectedError_EndsTheJobAsFailed()
        {
            Guid id = await world.AddMessage(new TestMessageSpec { Subject = "x", Recipients = new[] { "alice@example.com" } });
            var created = await Service().CreateAsync(alice.Id, new ExportJobRequest { Format = "eml", Mode = "selected", MessageIds = new[] { id } });
            using (var db = world.NewContext())
            {
                db.ExportJobs.Single(j => j.Id == created.Value.Id).RequestJson = "{damaged";
                await db.SaveChangesAsync();
            }

            await Runner().RunAsync(created.Value.Id, CancellationToken.None);

            ExportJobView job = await Service().GetAsync(alice.Id, created.Value.Id);
            job.Status.Should().Be("Failed");
            job.CanDownload.Should().BeFalse();
        }

        [Fact]
        public async Task ActiveJobsOfOneUser_AreLimited_AndCancellingFreesASlot()
        {
            Guid id = await world.AddMessage(new TestMessageSpec { Subject = "x", Recipients = new[] { "alice@example.com" } });
            ExportJobRequest Request() => new() { Format = "eml", Mode = "selected", MessageIds = new[] { id } };
            Guid first = Guid.Empty;
            for (int i = 0; i < ExportJobService.MaxActiveJobsPerUser; i++)
            {
                var created = await Service().CreateAsync(alice.Id, Request());
                created.Outcome.Should().Be(ExportServiceOutcome.Ok);
                first = first == Guid.Empty ? created.Value.Id : first;
            }

            (await Service().CreateAsync(alice.Id, Request())).Outcome.Should().Be(ExportServiceOutcome.Invalid);

            await Service().CancelOrDeleteAsync(alice.Id, first);
            (await Service().CreateAsync(alice.Id, Request())).Outcome.Should().Be(ExportServiceOutcome.Ok);
        }
    }
}
