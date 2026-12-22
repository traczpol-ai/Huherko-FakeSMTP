using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AwesomeAssertions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.TUI;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11 (S11-020, S11-022): workbooks with emoji at the length limits, settings saved in the terminal.</summary>
    public class WorkbookAndTerminalSettingsTests : IDisposable
    {
        private readonly string file = Path.Combine(Path.GetTempPath(), "fakesmtp-stage11-" + Guid.NewGuid().ToString("N") + ".json");

        public void Dispose()
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void Xlsx_TextAndFolderNamesCutInsideAnEmoji_GiveAValidWorkbook(int shift)
        {
            string text = new string('a', shift) + string.Concat(Enumerable.Repeat("😀", 20_000));
            string folder = new string('f', shift) + string.Concat(Enumerable.Repeat("😀", 20));
            var columns = ExportColumns.All.Where(c => c.Key == "subject").ToList();
            using var output = new MemoryStream();
            using (var writer = new XlsxTabularWriter(output, columns, new TabularOptions { SheetPerFolder = true }))
            {
                writer.AddRow(folder, [text]);
                writer.AddRow(folder + "x", [text]);   // the same 31 characters: gets a number
                writer.AddRow("\ud83d", ["half a pair \ud83d"]);
                writer.Finish();
                writer.TruncatedCells.Should().Be(2);
            }

            output.Position = 0;
            using var document = SpreadsheetDocument.Open(output, false);
            new OpenXmlValidator().Validate(document).Should().BeEmpty();
            string[] names = document.WorkbookPart!.Workbook.Descendants<Sheet>().Select(s => s.Name!.Value!).ToArray();
            names.Should().HaveCount(3).And.OnlyHaveUniqueItems().And.OnlyContain(n => n.Length <= 31);
        }

        [Fact]
        public async Task SavingInTheTerminal_KeepsTheOtherSections()
        {
            await File.WriteAllTextAsync(file, """{ "DesktopOptions": { "MinimiseToTrayIcon": true }, /* note */ "ServerOptions": { "Port": 25 } }""");

            await SettingsManager.SaveSettings(file, new ServerOptions { Port = 2525 }, new RelayOptions());

            var saved = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
            saved["DesktopOptions"]!["MinimiseToTrayIcon"]!.GetValue<bool>().Should().BeTrue();
            saved["ServerOptions"]!["Port"]!.GetValue<int>().Should().Be(2525);
            File.Exists(file + ".tmp").Should().BeFalse();
        }

        [Fact]
        public async Task SavingInTheTerminal_CreatesAMissingFile_AndRefusesToReplaceADamagedOne()
        {
            await SettingsManager.SaveSettings(file, new ServerOptions(), new RelayOptions());
            JsonNode.Parse(await File.ReadAllTextAsync(file))!["RelayOptions"].Should().NotBeNull();

            await File.WriteAllTextAsync(file, "{ damaged");
            await Assert.ThrowsAnyAsync<Exception>(() => SettingsManager.SaveSettings(file, new ServerOptions(), new RelayOptions()));
            (await File.ReadAllTextAsync(file)).Should().Be("{ damaged");
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("  ", null)]
        [InlineData("1143", 1143)]
        [InlineData("0", 0)]
        [InlineData("65535", 65535)]
        [InlineData("65536", 143)]
        [InlineData("-1", 143)]
        [InlineData("abc", 143)]
        public void TerminalSettings_EmptyMailPortMeansOff(string text, int? expected)
        {
            SettingsDialog.ParseOptionalPort(text, 143).Should().Be(expected);
        }

        [Fact]
        public void TerminalSettings_ProtocolThatIsOffStaysOff()
        {
            SettingsDialog.ParseOptionalPort(SettingsDialog.PortText(null), null).Should().BeNull();
            SettingsDialog.ParseOptionalPort(SettingsDialog.PortText(143), 143).Should().Be(143);
        }

        [Fact]
        public async Task Terminal_DeleteAll_EmptiesEveryMailbox()
        {
            var repository = Substitute.For<IMessagesRepository>();

            await MessagesTab.DeleteAllMessages(repository, ["Default", "Second"]);

            await repository.Received(1).DeleteAllMessages("Default");
            await repository.Received(1).DeleteAllMessages("Second");
        }
    }
}
