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
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Search;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-064: eksport CSV i XLSX oraz EML/MSG jako zadania w tle, uprawnienia EXPORT_*, izolacja, anulowanie, wygasanie plików, szablony.</summary>
    public class ExportTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-export-" + Guid.NewGuid().ToString("N"));
        private readonly ExportQueue queue = new();
        private readonly ServerOptions serverOptions = new() { ExportMaxMessages = 1000, ExportRetentionHours = 24 };
        private AppUser alice;
        private AppUser bob;
        private AppUser admin;

        public void Dispose()
        {
            world.Dispose();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        private ExportFileStore Store => new(dir);

        private ExportJobService Service(AppUser user = null) =>
            new(world.NewContext(), queue, Store, world.AuditLogFor(user == null ? null : AclWorld.HttpContextFor(user)));

        private ExportRunner Runner()
        {
            var context = world.NewContext();
            var access = new MessageAccessService(context);
            return new ExportRunner(context, access, new MessageExportService(context, access), new UserFolderService(context, access), world.AuditLogFor(),
                Store, new TestOptionsMonitor<ServerOptions>(serverOptions));
        }

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)(ExportFormats.Eml | ExportFormats.Msg | ExportFormats.Csv | ExportFormats.Xlsx));
        }

        private async Task<Guid> AddMessage(string subject, string recipient, DateTime? received = null, string html = null) =>
            await world.AddMessage(new TestMessageSpec
            {
                Subject = subject,
                Recipients = new[] { recipient },
                ReceivedDate = received,
                HtmlBody = html,
            });

        private async Task<ExportJobView> Create(AppUser user, ExportJobRequest request)
        {
            var result = await Service(user).CreateAsync(user.Id, request);
            result.Outcome.Should().Be(ExportServiceOutcome.Ok, string.Join(";", result.Errors));
            return result.Value;
        }

        private async Task<ExportJobView> RunJob(AppUser user, ExportJobRequest request)
        {
            ExportJobView created = await Create(user, request);
            await Runner().RunAsync(created.Id, CancellationToken.None);
            return await Service(user).GetAsync(user.Id, created.Id);
        }

        private async Task<byte[]> Download(AppUser user, Guid jobId)
        {
            var file = await Service(user).OpenDownloadAsync(user.Id, jobId);
            file.Should().NotBeNull();
            using var stream = file.Value.Stream;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return buffer.ToArray();
        }

        /// <summary>Mały parser CSV (RFC 4180) do odczytu wyników.</summary>
        private static List<List<string>> ParseCsv(string text, char delimiter = ',')
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        quoted = false;
                    }
                    else
                    {
                        cell.Append(c);
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c == delimiter)
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                }
                else if (c == '\r')
                {
                }
                else if (c == '\n')
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                    rows.Add(row);
                    row = new List<string>();
                }
                else
                {
                    cell.Append(c);
                }
            }

            return rows;
        }

        private static ExportJobRequest CsvOf(params Guid[] ids) => new() { Format = "csv", Mode = "selected", MessageIds = ids, Columns = new[] { "subject", "folder", "isRead" } };

        [Fact]
        public async Task Csv_ContainsOnlyTheSelectedColumns_InTheChosenOrder_AndOnlyMessagesInScope()
        {
            await Seed();
            Guid a1 = await AddMessage("Alice one", "alice@example.com");
            Guid secret = await AddMessage("Bob secret", "bob@example.com");

            var job = await RunJob(alice, new ExportJobRequest
            {
                Format = "csv", Mode = "selected", MessageIds = new[] { a1, secret }, Columns = new[] { "subject", "folder", "isRead" },
            });

            job.Status.Should().Be("Completed");
            job.ProcessedCount.Should().Be(1, "wiadomość Boba jest poza zakresem Alice i nie trafia do pliku");
            string csv = Encoding.UTF8.GetString(await Download(alice, job.Id));
            csv.Should().NotContain("Bob secret");
            var rows = ParseCsv(csv);
            rows[0].Should().Equal("Subject", "Folder", "Read");
            rows.Should().HaveCount(2);
            rows[1].Should().Equal("Alice one", "Inbox", "No");
        }

        [Fact]
        public async Task Csv_ProtectsAgainstFormulaInjection_AndKeepsPolishCharactersAndSpecialCharacters()
        {
            await Seed();
            Guid f1 = await AddMessage("=HYPERLINK(\"http://evil.example\",\"x\")", "alice@example.com");
            Guid f2 = await AddMessage("+1+1", "alice@example.com");
            Guid f3 = await AddMessage("@SUM(A1)", "alice@example.com");
            Guid f4 = await AddMessage("Zażółć gęślą jaźń, \"cytat\"", "alice@example.com");

            var job = await RunJob(alice, new ExportJobRequest { Format = "csv", Mode = "selected", MessageIds = new[] { f1, f2, f3, f4 }, Columns = new[] { "subject" } });

            var rows = ParseCsv(Encoding.UTF8.GetString(await Download(alice, job.Id)));
            string[] subjects = rows.Skip(1).Select(r => r[0]).ToArray();
            subjects.Should().Contain("'=HYPERLINK(\"http://evil.example\",\"x\")");
            subjects.Should().Contain("'+1+1");
            subjects.Should().Contain("'@SUM(A1)");
            subjects.Should().Contain("Zażółć gęślą jaźń, \"cytat\"");
            subjects.Should().OnlyContain(s => !(s.StartsWith("=") || s.StartsWith("+") || s.StartsWith("@") || s.StartsWith("-")));
        }

        [Fact]
        public async Task Csv_Options_SemicolonBomAndNoHeader()
        {
            await Seed();
            Guid id = await AddMessage("Opcje", "alice@example.com");

            var job = await RunJob(alice, new ExportJobRequest
            {
                Format = "csv", Mode = "selected", MessageIds = new[] { id }, Columns = new[] { "subject", "isRead" },
                Options = new Dictionary<string, string> { ["delimiter"] = "semicolon", ["bom"] = "true", ["header"] = "false" },
            });

            byte[] bytes = await Download(alice, job.Id);
            bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
            var rows = ParseCsv(Encoding.UTF8.GetString(bytes).TrimStart('﻿'), ';');
            rows.Should().HaveCount(1);
            rows[0].Should().Equal("Opcje", "No");
        }

        [Fact]
        public async Task Xlsx_IsAValidWorkbook_WithHeaderFilterFrozenRowDatesAndTextCells()
        {
            await Seed();
            Guid id1 = await AddMessage("=cmd|' /C calc'!A0", "alice@example.com", new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc));
            Guid id2 = await AddMessage("Zażółć", "alice@example.com", new DateTime(2026, 5, 7, 7, 8, 9, DateTimeKind.Utc));

            var job = await RunJob(alice, new ExportJobRequest { Format = "xlsx", Mode = "selected", MessageIds = new[] { id1, id2 }, Columns = new[] { "subject", "receivedDate", "size" } });

            job.Status.Should().Be("Completed");
            byte[] bytes = await Download(alice, job.Id);
            using var stream = new MemoryStream(bytes);
            using SpreadsheetDocument document = SpreadsheetDocument.Open(stream, false);
            new OpenXmlValidator().Validate(document).Select(e => e.Description).Should().BeEmpty("skoroszyt ma być zgodny ze schematem Office Open XML");

            Worksheet sheet = document.WorkbookPart.WorksheetParts.Single().Worksheet;
            sheet.Descendants<Pane>().Single().State!.Value.Should().Be(PaneStateValues.Frozen);
            sheet.Descendants<AutoFilter>().Single().Reference!.Value.Should().Be("A1:C3");
            var rows = sheet.Descendants<Row>().ToList();
            rows.Should().HaveCount(3);
            string Text(Cell c) => c.InlineString!.Text!.Text;
            rows[0].Elements<Cell>().Select(Text).Should().Equal("Subject", "Received", "Size");
            Cell formula = rows[1].Elements<Cell>().First();
            Text(formula).Should().Be("=cmd|' /C calc'!A0", "tekst pozostaje niezmieniony, ale komórka jest typu tekst z quotePrefix, nigdy formułą");
            formula.CellFormula.Should().BeNull();
            formula.DataType!.Value.Should().Be(CellValues.InlineString);
            Stylesheet styles = document.WorkbookPart.WorkbookStylesPart.Stylesheet;
            ((CellFormat)styles.CellFormats.ElementAt((int)formula.StyleIndex!.Value)).QuotePrefix!.Value.Should().BeTrue();
            Cell date = rows[1].Elements<Cell>().ElementAt(1);
            date.DataType.Should().BeNull();
            DateTime.FromOADate(double.Parse(date.CellValue!.Text, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(new DateTime(2026, 5, 6, 7, 8, 9));
            Text(rows[2].Elements<Cell>().First()).Should().Be("Zażółć");
        }

        [Fact]
        public void Xlsx_SplitsSheetsAtTheRowLimit_AndCanUseOneSheetPerFolder_AndTruncatesHugeCells()
        {
            var columns = ExportColumns.All.Where(c => c.Key == "subject" || c.Key == "folder").ToList();
            using var split = new MemoryStream();
            using (var writer = new XlsxTabularWriter(split, columns, new TabularOptions { MaxRowsPerSheet = 3 }))
            {
                for (int i = 0; i < 5; i++)
                {
                    writer.AddRow("Inbox", new object[] { "m" + i, "Inbox" });
                }

                writer.Finish();
            }

            using (var doc = SpreadsheetDocument.Open(new MemoryStream(split.ToArray()), false))
            {
                doc.WorkbookPart.Workbook.Descendants<Sheet>().Select(s => s.Name!.Value).Should().Equal("Messages", "Messages (2)", "Messages (3)");
                doc.WorkbookPart.WorksheetParts.SelectMany(p => p.Worksheet.Descendants<Row>()).Count().Should().Be(8, "5 wierszy danych i 3 nagłówki");
                new OpenXmlValidator().Validate(doc).Should().BeEmpty();
            }

            using var perFolder = new MemoryStream();
            int truncated;
            using (var writer = new XlsxTabularWriter(perFolder, columns, new TabularOptions { SheetPerFolder = true }))
            {
                writer.AddRow("Inbox", new object[] { new string('x', 40000), "Inbox" });
                writer.AddRow("Projekty/Alfa", new object[] { "a", "Projekty/Alfa" });
                writer.AddRow("Projekty/Alfa", new object[] { "b", "Projekty/Alfa" });
                writer.Finish();
                truncated = writer.TruncatedCells;
            }

            truncated.Should().Be(1);
            using var doc2 = SpreadsheetDocument.Open(new MemoryStream(perFolder.ToArray()), false);
            doc2.WorkbookPart.Workbook.Descendants<Sheet>().Select(s => s.Name!.Value).Should().Equal("Inbox", "ProjektyAlfa");
            new OpenXmlValidator().Validate(doc2).Should().BeEmpty();
        }

        [Fact]
        public async Task Folders_ExportKeepsPerUserFolders_AndSubfolders()
        {
            await Seed();
            Guid inInbox = await AddMessage("W Odebranych", "alice@example.com");
            Guid inProject = await AddMessage("W projekcie", "alice@example.com");
            Guid inSub = await AddMessage("W podfolderze", "alice@example.com");
            var context = world.NewContext();
            var svc = new UserFolderService(context, new MessageAccessService(context));
            UserFolderView project = (await svc.CreateAsync(alice.Id, null, "Projekty")).Folder;
            UserFolderView sub = (await svc.CreateAsync(alice.Id, project.Id, "Alfa")).Folder;
            var principal = await new MessageAccessService(world.NewContext()).GetPrincipalAsync(alice.Id);
            await svc.MoveAsync(principal, new[] { inProject }, project.Id, copy: false);
            await svc.MoveAsync(principal, new[] { inSub }, sub.Id, copy: false);

            var flat = await RunJob(alice, new ExportJobRequest { Format = "csv", Mode = "folders", Folders = new[] { "Projekty" }, Columns = new[] { "subject", "folder" } });
            var withSub = await RunJob(alice, new ExportJobRequest { Format = "csv", Mode = "folders", Folders = new[] { "Projekty" }, IncludeSubfolders = true, Columns = new[] { "subject", "folder" } });

            ParseCsv(Encoding.UTF8.GetString(await Download(alice, flat.Id))).Skip(1).Select(r => r[0]).Should().Equal("W projekcie");
            var all = ParseCsv(Encoding.UTF8.GetString(await Download(alice, withSub.Id))).Skip(1).ToList();
            all.Select(r => r[0]).Should().BeEquivalentTo("W projekcie", "W podfolderze");
            all.Single(r => r[0] == "W podfolderze")[1].Should().Be("Projekty/Alfa");
        }

        [Fact]
        public async Task SearchAndDateRange_SelectOnlyMatchingMessages()
        {
            await Seed();
            await AddMessage("Faktura styczeń", "alice@example.com", new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc));
            await AddMessage("Faktura luty", "alice@example.com", new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc));
            await AddMessage("Zaproszenie", "alice@example.com", new DateTime(2026, 2, 11, 0, 0, 0, DateTimeKind.Utc));

            var text = await RunJob(alice, new ExportJobRequest { Format = "csv", Mode = "search", SearchTerms = "faktura", Columns = new[] { "subject" } });
            var range = await RunJob(alice, new ExportJobRequest
            {
                Format = "csv", Mode = "all", DateFrom = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), DateTo = new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc), Columns = new[] { "subject" },
            });

            ParseCsv(Encoding.UTF8.GetString(await Download(alice, text.Id))).Skip(1).Select(r => r[0]).Should().BeEquivalentTo("Faktura styczeń", "Faktura luty");
            ParseCsv(Encoding.UTF8.GetString(await Download(alice, range.Id))).Skip(1).Select(r => r[0]).Should().BeEquivalentTo("Faktura luty", "Zaproszenie");
        }

        [Fact]
        public async Task Permissions_AreRequiredPerFormat_AndGroupsAddToThem_AndDisabledGroupsDoNot()
        {
            await Seed();
            Guid id = await AddMessage("Uprawnienia", "alice@example.com");

            var denied = await Service(alice).CreateAsync(alice.Id, new ExportJobRequest { Format = "pdf", Mode = "selected", MessageIds = new[] { id } });
            denied.Outcome.Should().Be(ExportServiceOutcome.Forbidden);
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.ExportDenied);

            long enabled = await world.CreateUserGroup("exporters", true, alice.Id);
            long disabled = await world.CreateUserGroup("off", false, alice.Id);
            using (var ctx = world.NewContext())
            {
                ctx.UserGroups.Single(g => g.Id == enabled).ExportFormats = (int)ExportFormats.Pdf;
                ctx.UserGroups.Single(g => g.Id == disabled).ExportFormats = (int)ExportFormats.Pst;
                ctx.SaveChanges();
            }

            ExportFormats effective = await Service(alice).GetPermissionsAsync(alice.Id);
            effective.HasFlag(ExportFormats.Pdf).Should().BeTrue("uprawnienie grupowe");
            effective.HasFlag(ExportFormats.Csv).Should().BeTrue("uprawnienie bezpośrednie");
            effective.HasFlag(ExportFormats.Pst).Should().BeFalse("wyłączona grupa nic nie nadaje");
            (await Service(admin).GetPermissionsAsync(admin.Id)).HasFlag(ExportFormats.Pst).Should().BeTrue("administrator ma wszystkie formaty");
            (await Service(admin).GetPermissionsAsync(admin.Id)).HasFlag(ExportFormats.OtherUsers).Should().BeFalse("cudze skrzynki wymagają jawnego uprawnienia także od administratora");
        }

        [Fact]
        public async Task ExportingAnotherUsersMailbox_NeedsTheExplicitPermission_AndUsesThatUsersScope()
        {
            await Seed();
            await AddMessage("Dla Alice", "alice@example.com");
            await AddMessage("Dla Boba", "bob@example.com");
            var request = new ExportJobRequest { Format = "csv", Mode = "all", TargetUserId = bob.Id, Columns = new[] { "subject" } };

            (await Service(admin).CreateAsync(admin.Id, request)).Outcome.Should().Be(ExportServiceOutcome.Forbidden);
            (await Service(alice).CreateAsync(alice.Id, request)).Outcome.Should().Be(ExportServiceOutcome.Forbidden);

            world.UpdateUser(admin.Id, u => u.ExportFormats = (int)ExportFormats.OtherUsers);
            var job = await RunJob(admin, request);
            ParseCsv(Encoding.UTF8.GetString(await Download(admin, job.Id))).Skip(1).Select(r => r[0]).Should().Equal("Dla Boba");
        }

        [Fact]
        public async Task PermissionRevokedBeforeTheJobRuns_StopsTheExport_WithoutAFile()
        {
            await Seed();
            Guid id = await AddMessage("Cofnięte", "alice@example.com");
            ExportJobView created = await Create(alice, CsvOf(id));
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)ExportFormats.Eml);

            await Runner().RunAsync(created.Id, CancellationToken.None);

            ExportJobView job = await Service(alice).GetAsync(alice.Id, created.Id);
            job.Status.Should().Be("Failed");
            job.CanDownload.Should().BeFalse();
            job.Messages.Should().Contain(m => m.Contains("permission"));
            (!Directory.Exists(dir) || Directory.GetFiles(dir).Length == 0).Should().BeTrue();
        }

        [Fact]
        public async Task JobsAreIsolatedBetweenUsers()
        {
            await Seed();
            world.UpdateUser(bob.Id, u => u.ExportFormats = (int)ExportFormats.Csv);
            Guid id = await AddMessage("Prywatne", "alice@example.com");
            var job = await RunJob(alice, CsvOf(id));

            (await Service(bob).GetAsync(bob.Id, job.Id)).Should().BeNull();
            (await Service(bob).OpenDownloadAsync(bob.Id, job.Id)).Should().BeNull();
            (await Service(bob).CancelOrDeleteAsync(bob.Id, job.Id)).Should().BeNull();
            (await Service(bob).ListAsync(bob.Id)).Should().BeEmpty();
            (await Service(alice).ListAsync(alice.Id)).Should().ContainSingle(j => j.Id == job.Id);
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().NotBeNull();
        }

        [Fact]
        public async Task Download_IsRefused_AfterTheOwnerLosesThePermissionOrIsDisabled_R3_001()
        {
            await Seed();
            Guid id = await AddMessage("Poufne", "alice@example.com");
            var job = await RunJob(alice, CsvOf(id));
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().NotBeNull();

            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)ExportFormats.Eml);
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().BeNull("the CSV permission was revoked");

            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)ExportFormats.Csv);
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().NotBeNull();

            world.UpdateUser(alice.Id, u => u.IsEnabled = false);
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().BeNull("a disabled account has no export rights");
        }

        [Fact]
        public async Task Cancelling_AQueuedJob_PreventsItFromRunning_AndDeletingRemovesTheFile()
        {
            await Seed();
            Guid id = await AddMessage("Anulowane", "alice@example.com");
            ExportJobView created = await Create(alice, CsvOf(id));
            (await Service(alice).CancelOrDeleteAsync(alice.Id, created.Id)).Status.Should().Be("Cancelled");

            await Runner().RunAsync(created.Id, CancellationToken.None);
            (await Service(alice).GetAsync(alice.Id, created.Id)).CanDownload.Should().BeFalse();

            var done = await RunJob(alice, CsvOf(id));
            Directory.GetFiles(dir).Should().HaveCount(1);
            await Service(alice).CancelOrDeleteAsync(alice.Id, done.Id);
            Directory.GetFiles(dir).Should().BeEmpty();
            (await Service(alice).GetAsync(alice.Id, done.Id)).Should().BeNull();
            world.AuditEvents().Select(e => e.Action).Should().Contain(new[] { AuditActions.ExportCancelled, AuditActions.ExportDeleted });
        }

        [Fact]
        public async Task LargeExports_AreRefusedAboveTheConfiguredLimit_AndProgressIsReported()
        {
            await Seed();
            serverOptions.ExportMaxMessages = 2;
            var ids = new List<Guid>();
            for (int i = 0; i < 3; i++)
            {
                ids.Add(await AddMessage("M" + i, "alice@example.com"));
            }

            var tooMany = await RunJob(alice, CsvOf(ids.ToArray()));
            tooMany.Status.Should().Be("Failed");
            tooMany.Messages.Should().Contain(m => m.Contains("limit"));

            serverOptions.ExportMaxMessages = 1000;
            var ok = await RunJob(alice, CsvOf(ids.ToArray()));
            ok.Status.Should().Be("Completed");
            ok.TotalCount.Should().Be(3);
            ok.ProcessedCount.Should().Be(3);
            ok.ProgressPercent.Should().Be(100);
        }

        [Fact]
        public async Task EmlExport_IsAZipWithTheOriginalMessagesInFolderDirectories()
        {
            await Seed();
            Guid id = await AddMessage("Oryginał", "alice@example.com", html: "<p>Treść</p>");
            byte[] original = world.Find(id).Data;

            var job = await RunJob(alice, new ExportJobRequest { Format = "eml", Mode = "selected", MessageIds = new[] { id } });

            job.Status.Should().Be("Completed");
            using var zip = new ZipArchive(new MemoryStream(await Download(alice, job.Id)));
            ZipArchiveEntry entry = zip.Entries.Single();
            entry.FullName.Should().StartWith("Inbox/").And.EndWith(".eml");
            using var content = new MemoryStream();
            using (Stream s = entry.Open())
            {
                s.CopyTo(content);
            }

            content.ToArray().Should().Equal(original, "eksport zachowuje oryginalną wiadomość bajt w bajt");
        }

        [Fact]
        public async Task ExpiredFilesAreRemoved_AndOrphansToo()
        {
            await Seed();
            Guid id = await AddMessage("Wygasa", "alice@example.com");
            var job = await RunJob(alice, CsvOf(id));
            Directory.GetFiles(dir).Should().HaveCount(1);
            string orphan = Path.Combine(dir, "orphan.bin");
            File.WriteAllText(orphan, "x");
            File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddDays(-1));

            await ExportBackgroundService.CleanupAsync(world.NewContext(), Store, DateTime.UtcNow.AddHours(25), CancellationToken.None);

            Directory.GetFiles(dir).Should().BeEmpty();
            (await Service(alice).GetAsync(alice.Id, job.Id)).Status.Should().Be("Expired");
            (await Service(alice).OpenDownloadAsync(alice.Id, job.Id)).Should().BeNull();
        }

        [Fact]
        public void FileStore_RejectsPathTraversal()
        {
            Action act = () => Store.PathOf("../secret");
            act.Should().Throw<ArgumentException>();
            ((Action)(() => Store.PathOf("a/b"))).Should().Throw<ArgumentException>();
            Store.PathOf(ExportFileStore.StoredName(Guid.NewGuid())).Should().StartWith(Path.GetFullPath(dir));
        }

        [Fact]
        public async Task Audit_RecordsTheExportWithoutMessageContent()
        {
            await Seed();
            Guid id = await AddMessage("TAJNY-TEMAT-12345", "alice@example.com");
            var job = await RunJob(alice, CsvOf(id));
            await Download(alice, job.Id);

            var events = world.AuditEvents().Where(e => e.Action.StartsWith("export.")).ToList();
            events.Select(e => e.Action).Should().Contain(new[] { AuditActions.ExportCreated, AuditActions.ExportCompleted, AuditActions.ExportDownloaded });
            events.Should().OnlyContain(e => !(e.DetailsJson ?? string.Empty).Contains("TAJNY") && !(e.TargetName ?? string.Empty).Contains("TAJNY"));
            events.Single(e => e.Action == AuditActions.ExportCompleted).DetailsJson.Should().Contain("\"messages\":1");
        }

        [Fact]
        public async Task Templates_ArePerUser_AdministratorsCanCreateGlobalOnes_AndFillTheRequest()
        {
            await Seed();
            var service = Service(alice);
            var mine = await service.SaveTemplateAsync(alice.Id, false, null, new ExportTemplateInput { Name = "Moje", Format = "csv", Columns = new[] { "subject", "receivedDate" }, Options = new Dictionary<string, string> { ["delimiter"] = "semicolon" } });
            mine.Outcome.Should().Be(ExportServiceOutcome.Ok);
            (await service.SaveTemplateAsync(alice.Id, false, null, new ExportTemplateInput { Name = "Globalny", Format = "csv", IsGlobal = true })).Outcome.Should().Be(ExportServiceOutcome.Forbidden);
            (await Service(admin).SaveTemplateAsync(admin.Id, true, null, new ExportTemplateInput { Name = "Dla wszystkich", Format = "csv", Columns = new[] { "subject" }, IsGlobal = true })).Outcome.Should().Be(ExportServiceOutcome.Ok);

            (await Service(bob).ListTemplatesAsync(bob.Id)).Select(t => t.Name).Should().Equal("Dla wszystkich");
            (await service.ListTemplatesAsync(alice.Id)).Select(t => t.Name).Should().Equal("Dla wszystkich", "Moje");
            (await Service(bob).SaveTemplateAsync(bob.Id, false, mine.Value.Id, new ExportTemplateInput { Name = "x", Format = "csv" })).Outcome.Should().Be(ExportServiceOutcome.NotFound);
            (await Service(bob).DeleteTemplateAsync(bob.Id, false, mine.Value.Id)).Should().BeFalse();

            Guid id = await AddMessage("Z szablonu", "alice@example.com");
            var job = await RunJob(alice, new ExportJobRequest { Mode = "selected", MessageIds = new[] { id }, TemplateId = mine.Value.Id });
            job.Format.Should().Be("csv");
            var rows = ParseCsv(Encoding.UTF8.GetString(await Download(alice, job.Id)), ';');
            rows[0].Should().Equal("Subject", "Received");
        }

        [Fact]
        public async Task Validation_RejectsUnknownFormatsColumnsOptionsAndEmptySelections()
        {
            await Seed();
            Guid id = await AddMessage("Walidacja", "alice@example.com");
            async Task<ExportServiceOutcome> Outcome(ExportJobRequest r) => (await Service(alice).CreateAsync(alice.Id, r)).Outcome;

            (await Outcome(new ExportJobRequest { Format = "doc", MessageIds = new[] { id } })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", MessageIds = new[] { id }, Columns = new[] { "nope" } })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", MessageIds = new[] { id }, Columns = new[] { "subject", "subject" } })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", MessageIds = new[] { id }, Options = new Dictionary<string, string> { ["evil"] = "1" } })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", Mode = "selected" })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", Mode = "folders" })).Should().Be(ExportServiceOutcome.Invalid);
            (await Outcome(new ExportJobRequest { Format = "csv", Mode = "weird" })).Should().Be(ExportServiceOutcome.Invalid);
        }

        [Fact]
        public async Task Api_CreateReturnsAccepted_AndOtherUsersCannotDownload()
        {
            await Seed();
            world.UpdateUser(bob.Id, u => u.ExportFormats = (int)ExportFormats.Csv);
            Guid id = await AddMessage("API", "alice@example.com");
            ExportsController ControllerFor(AppUser user)
            {
                var http = AclWorld.HttpContextFor(user);
                return new ExportsController(Service(user)) { ControllerContext = new ControllerContext { HttpContext = http } };
            }

            IActionResult created = await ControllerFor(alice).Create(CsvOf(id));
            var view = (ExportJobView)((AcceptedAtActionResult)created).Value;
            await Runner().RunAsync(view.Id, CancellationToken.None);

            (await ControllerFor(alice).Download(view.Id)).Should().BeOfType<FileStreamResult>();
            (await ControllerFor(bob).Download(view.Id)).Should().BeOfType<NotFoundResult>();
            (await ControllerFor(bob).Get(view.Id)).Should().BeOfType<NotFoundResult>();
            (await ControllerFor(bob).Delete(view.Id)).Should().BeOfType<NotFoundResult>();
            var forbidden = await ControllerFor(bob).Create(new ExportJobRequest { Format = "xlsx", MessageIds = new[] { id } });
            ((ObjectResult)forbidden).StatusCode.Should().Be(403);
            var options = await ControllerFor(alice).Options();
            options.Formats.Should().BeEquivalentTo("eml", "msg", "csv", "xlsx");
            options.Columns.Should().Contain(c => c.Key == "subject" && c.IsDefault);
        }

        [Fact]
        public async Task LegacyEmlAndMsgDownloads_NeedTheirPermissions_ButExistingAccountsKeepThem()
        {
            await Seed();
            Guid id = await AddMessage("Legacy", "alice@example.com");
            var allowed = await world.TransferControllerFor(bob).Export(new MessageTransferController.ExportRequest { Ids = new[] { id }, Format = "msg" });
            ((ObjectResult)allowed).StatusCode.Should().Be(404, "Bob ma uprawnienie MSG, ale nie ma dostępu do wiadomości Alice: to 404, nie 403");

            world.UpdateUser(alice.Id, u => u.ExportFormats = 0);
            var denied = await world.TransferControllerFor(alice).Export(new MessageTransferController.ExportRequest { Ids = new[] { id }, Format = "eml" });
            ((ObjectResult)denied).StatusCode.Should().Be(403);
            world.UpdateUser(alice.Id, u => u.ExportFormats = 3);
            var ok = await world.TransferControllerFor(alice).Export(new MessageTransferController.ExportRequest { Ids = new[] { id }, Format = "eml" });
            ok.Should().BeOfType<FileContentResult>();
        }
    }
}
