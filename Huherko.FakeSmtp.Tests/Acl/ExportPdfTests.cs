using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Export.Pdf;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-064: eksport PDF (własny zapis PDF z osadzonym podzbiorem DejaVu Sans).</summary>
    public class ExportPdfTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-exportpdf-" + Guid.NewGuid().ToString("N"));
        private readonly ExportQueue queue = new();
        private readonly ServerOptions serverOptions = new() { ExportMaxMessages = 1000, ExportRetentionHours = 24 };
        private AppUser alice;
        private AppUser bob;

        public void Dispose()
        {
            world.Dispose();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        private ExportFileStore Store => new(dir);

        private ExportJobService Service(AppUser user) => new(world.NewContext(), queue, Store, world.AuditLogFor(AclWorld.HttpContextFor(user)));

        private ExportRunner Runner()
        {
            var context = world.NewContext();
            var access = new MessageAccessService(context);
            return new ExportRunner(context, access, new MessageExportService(context, access), new UserFolderService(context, access), world.AuditLogFor(),
                Store, new TestOptionsMonitor<ServerOptions>(serverOptions));
        }

        private void Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)(ExportFormats.Eml | ExportFormats.Pdf));
        }

        private Task<Guid> AddMessage(string subject, string recipient = "alice@example.com", string html = null, (string, string, byte[])[] attachments = null) =>
            world.AddMessage(new TestMessageSpec { Subject = subject, Recipients = new[] { recipient }, HtmlBody = html, Attachments = attachments });

        private async Task<(ExportJobView Job, byte[] File)> RunJob(Guid[] ids, Dictionary<string, string> options = null)
        {
            var result = await Service(alice).CreateAsync(alice.Id, new ExportJobRequest { Format = "pdf", Mode = "selected", MessageIds = ids, Options = options });
            result.Outcome.Should().Be(ExportServiceOutcome.Ok, string.Join(";", result.Errors));
            await Runner().RunAsync(result.Value.Id, CancellationToken.None);
            ExportJobView job = await Service(alice).GetAsync(alice.Id, result.Value.Id);
            if (job.Status != "Completed")
            {
                return (job, null);
            }

            var file = await Service(alice).OpenDownloadAsync(alice.Id, job.Id);
            using var stream = file.Value.Stream;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return (job, buffer.ToArray());
        }

        /// <summary>Niezależny od generatora odczyt PDF: obiekty, strumienie Flate, mapy ToUnicode i tekst stron.</summary>
        private sealed class PdfReading
        {
            public string Raw { get; init; }

            public List<string> PageTexts { get; } = new();

            public string AllText => string.Join("\n", PageTexts);

            public static PdfReading Parse(byte[] pdf)
            {
                string raw = Encoding.Latin1.GetString(pdf);
                var reading = new PdfReading { Raw = raw };
                var cmaps = new List<Dictionary<string, int>>();
                var contents = new List<string>();
                foreach (Match m in Regex.Matches(raw, "(?<!end)stream\n"))
                {
                    int start = m.Index + m.Length;
                    int end = raw.IndexOf("\nendstream", start, StringComparison.Ordinal);
                    byte[] payload = pdf.Skip(start).Take(end - start).ToArray();
                    string text;
                    try
                    {
                        using var input = new MemoryStream(payload);
                        using var z = new ZLibStream(input, CompressionMode.Decompress);
                        using var output = new MemoryStream();
                        z.CopyTo(output);
                        text = Encoding.Latin1.GetString(output.ToArray());
                    }
                    catch (InvalidDataException)
                    {
                        continue;
                    }

                    if (text.Contains("beginbfchar"))
                    {
                        cmaps.Add(Regex.Matches(text, "<([0-9A-F]{4})> <([0-9A-F]{4})>").ToDictionary(x => x.Groups[1].Value, x => int.Parse(x.Groups[2].Value, NumberStyles.HexNumber)));
                    }
                    else if (text.Contains(" Tj"))
                    {
                        contents.Add(text);
                    }
                }

                foreach (string content in contents)
                {
                    var page = new StringBuilder();
                    foreach (Match m in Regex.Matches(content, @"/F(\d) [\d.]+ Tf [\d.\-]+ [\d.\-]+ Td <([0-9A-F]*)> Tj"))
                    {
                        Dictionary<string, int> map = cmaps[int.Parse(m.Groups[1].Value) - 1];
                        string hex = m.Groups[2].Value;
                        for (int i = 0; i + 4 <= hex.Length; i += 4)
                        {
                            page.Append((char)map[hex.Substring(i, 4)]);
                        }

                        page.Append('\n');
                    }

                    reading.PageTexts.Add(page.ToString());
                }

                return reading;
            }
        }

        private static string StripStreams(string raw) => Regex.Replace(raw, @"stream\r?\n.*?endstream", "stream endstream", RegexOptions.Singleline);

        [Fact]
        public void StripStreams_HidesBinaryData_ButKeepsActiveContentInDictionaries()
        {
            // Regresja: skompresowany strumień fontu może losowo zawierać "/AA" i nie jest aktywną treścią.
            string withBinary = "1 0 obj\n<< /Length 9 >>\nstream\nxx/AA/JS/URIxx\nendstream\nendobj\n";
            StripStreams(withBinary).Should().NotContain("/AA").And.NotContain("/JS");

            string withAction = "1 0 obj\n<< /OpenAction << /S /JavaScript /JS (app.alert(1)) >> >>\nendobj\n";
            StripStreams(withAction).Should().Contain("/JavaScript").And.Contain("/OpenAction");
        }

        private static void AssertValidStructure(byte[] pdf)
        {
            string raw = Encoding.Latin1.GetString(pdf);
            raw.Should().StartWith("%PDF-1.7");
            raw.TrimEnd().Should().EndWith("%%EOF");
            int startxref = int.Parse(Regex.Match(raw, @"startxref\n(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
            raw.Substring(startxref, 4).Should().Be("xref");
            int count = int.Parse(Regex.Match(raw.Substring(startxref), @"xref\n0 (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
            var offsets = Regex.Matches(raw.Substring(startxref), @"(\d{10}) 00000 n ").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            offsets.Should().HaveCount(count - 1);
            for (int i = 0; i < offsets.Count; i++)
            {
                raw.Substring(offsets[i], (i + 1).ToString(CultureInfo.InvariantCulture).Length + 6).Should().Be((i + 1) + " 0 obj", "każdy wpis xref wskazuje na swój obiekt");
            }

            // Strumienie (skompresowane fonty, pliki) to dane binarne: krótki napis jak "/AA" pojawia się w nich losowo,
            // więc szukamy aktywnej treści tylko poza strumieniami (błąd CI na tagu fork-v1.0.5).
            string structure = StripStreams(raw);
            foreach (string active in new[] { "/JavaScript", "/JS", "/URI", "/Launch", "/OpenAction", "/AA", "/AcroForm", "/RichMedia", "/SubmitForm" })
            {
                structure.Should().NotContain(active, "PDF nie zawiera aktywnej treści");
            }
        }

        [Fact]
        public async Task CombinedPdf_IsValid_KeepsPolishCharacters_HeadersAndBodies_AndOnlyMessagesInScope()
        {
            Seed();
            Guid a1 = await AddMessage("Zażółć gęślą jaźń ĄĘŚĆŁŃÓŹŻ");
            Guid a2 = await AddMessage("Faktura 42");
            Guid secret = await AddMessage("Bob secret", "bob@example.com");

            var (job, file) = await RunJob(new[] { a1, a2, secret }, new Dictionary<string, string> { ["messageId"] = "true" });

            job.Status.Should().Be("Completed", string.Join(";", job.Messages ?? new string[0]));
            job.FileName.Should().EndWith(".pdf");
            job.ProcessedCount.Should().Be(2);
            AssertValidStructure(file);
            PdfReading pdf = PdfReading.Parse(file);
            pdf.PageTexts.Should().HaveCount(2, "każda wiadomość zaczyna nową stronę");
            pdf.AllText.Should().Contain("Zażółć gęślą jaźń ĄĘŚĆŁŃÓŹŻ");
            pdf.AllText.Should().Contain("Body of Faktura 42");
            pdf.AllText.Should().Contain("sender@sender.example").And.Contain("alice@example.com");
            pdf.AllText.Should().Contain("Page 1 of 2");
            pdf.AllText.Should().NotContain("Bob secret");
            pdf.Raw.Should().Contain("/Type /Outlines").And.Contain("/ToUnicode");
        }

        [Fact]
        public async Task ZipMode_WritesOnePdfPerMessage_WithUniqueNames()
        {
            Seed();
            Guid a1 = await AddMessage("Raport");
            Guid a2 = await AddMessage("Raport");
            var (job, file) = await RunJob(new[] { a1, a2 }, new Dictionary<string, string> { ["pdfMode"] = "zip" });

            job.Status.Should().Be("Completed");
            job.FileName.Should().EndWith(".zip");
            using var zip = new ZipArchive(new MemoryStream(file));
            zip.Entries.Should().HaveCount(2);
            zip.Entries.Select(e => e.FullName).Should().OnlyHaveUniqueItems().And.OnlyContain(n => n.EndsWith(".pdf"));
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                using var s = entry.Open();
                using var buffer = new MemoryStream();
                s.CopyTo(buffer);
                AssertValidStructure(buffer.ToArray());
                PdfReading.Parse(buffer.ToArray()).AllText.Should().Contain("Body of Raport");
            }
        }

        [Fact]
        public async Task Options_TitlePage_TableOfContents_Landscape_AndNoPageNumbers()
        {
            Seed();
            Guid a1 = await AddMessage("Pierwsza");
            Guid a2 = await AddMessage("Druga");
            var (job, file) = await RunJob(new[] { a1, a2 }, new Dictionary<string, string>
            {
                ["titlePage"] = "true", ["toc"] = "true", ["orientation"] = "landscape", ["pageNumbers"] = "false", ["headers"] = "false", ["folder"] = "false", ["exportDate"] = "false",
            });

            job.Status.Should().Be("Completed");
            AssertValidStructure(file);
            PdfReading pdf = PdfReading.Parse(file);
            pdf.PageTexts.Should().HaveCount(4, "strona tytułowa, spis treści i dwie wiadomości");
            pdf.PageTexts[0].Should().Contain("Exported messages").And.Contain("2 message(s)");
            pdf.PageTexts[1].Should().Contain("Contents").And.Contain("1. Pierwsza").And.Contain("2. Druga");
            pdf.PageTexts[1].Should().Contain("3", "numer strony pierwszej wiadomości").And.Contain("4");
            pdf.AllText.Should().NotContain("Page 1 of");
            pdf.AllText.Should().NotContain("From").And.NotContain("Exported 20", "nagłówki i data eksportu są wyłączone");
            pdf.Raw.Should().Contain("/MediaBox [0 0 841.89 595.28]");
            pdf.Raw.Should().Contain("/Subtype /Link", "pozycje spisu treści prowadzą do stron");
        }

        [Fact]
        public async Task Attachments_AreListed_OrEmbedded_OrOmitted()
        {
            Seed();
            byte[] content = Encoding.UTF8.GetBytes("ATTACHMENT-CONTENT-" + new string('x', 200));
            Guid id = await AddMessage("Z załącznikiem", attachments: new[] { ("zażółć.txt", "text/plain", content) });

            var listed = await RunJob(new[] { id });
            PdfReading listedPdf = PdfReading.Parse(listed.File);
            listedPdf.AllText.Should().Contain("Attachments (1)").And.Contain("zażółć.txt");
            StripStreams(listedPdf.Raw).Should().NotContain("/EmbeddedFile");

            var embedded = await RunJob(new[] { id }, new Dictionary<string, string> { ["attachments"] = "embed" });
            AssertValidStructure(embedded.File);
            PdfReading embeddedPdf = PdfReading.Parse(embedded.File);
            embeddedPdf.Raw.Should().Contain("/EmbeddedFile").And.Contain("/Filespec");
            embeddedPdf.AllText.Should().Contain("embedded in this PDF");

            var none = await RunJob(new[] { id }, new Dictionary<string, string> { ["attachments"] = "none" });
            PdfReading.Parse(none.File).AllText.Should().NotContain("Attachments (");
        }

        [Fact]
        public async Task CharactersTheFontCannotShow_BecomeQuestionMarks_AndNothingBreaks()
        {
            Seed();
            Guid id = await AddMessage("Emoji \U0001F600 i 漢字 oraz\u200B kontrolne");
            var (job, file) = await RunJob(new[] { id });

            job.Status.Should().Be("Completed");
            AssertValidStructure(file);
            string text = PdfReading.Parse(file).AllText;
            text.Should().Contain("Emoji ? i ?? oraz kontrolne");
        }

        [Fact]
        public async Task PdfPermission_IsRequired()
        {
            Seed();
            Guid id = await AddMessage("Bez uprawnienia");
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)ExportFormats.Eml);

            var denied = await Service(alice).CreateAsync(alice.Id, new ExportJobRequest { Format = "pdf", Mode = "selected", MessageIds = new[] { id } });
            denied.Outcome.Should().Be(ExportServiceOutcome.Forbidden);
        }

        [Fact]
        public async Task LongTexts_WrapAndSpanSeveralPages()
        {
            Seed();
            var ids = new List<Guid>();
            string longWord = new string('W', 400);
            ids.Add(await AddMessage(string.Join(" ", Enumerable.Repeat("bardzo długi temat wiadomości", 300)) + " " + longWord));
            var (job, file) = await RunJob(ids.ToArray());

            job.Status.Should().Be("Completed");
            AssertValidStructure(file);
            PdfReading pdf = PdfReading.Parse(file);
            pdf.PageTexts.Count.Should().BeGreaterThan(1, "długi temat nie mieści się na jednej stronie");
            pdf.AllText.Replace("\n", string.Empty).Should().Contain(longWord.Substring(0, 20));
        }

        [Fact]
        public void HtmlText_DropsScriptsStylesTagsAndExternalReferences_ButKeepsVisibleText()
        {
            string html = "<html><head><title>t</title><style>p{color:red}</style></head><body><script>alert('x')</script><!-- hidden -->"
                + "<p>Pierwszy&nbsp;akapit &amp; <b>pogrubiony</b></p><img src=\"http://evil.example/p.png\"><a href=\"javascript:alert(1)\">link</a>"
                + "<ul><li>raz</li><li>dwa</li></ul><table><tr><td>A</td><td>B</td></tr></table></body></html>";

            string text = HtmlText.ToText(html);

            text.Should().Contain("Pierwszy akapit & pogrubiony").And.Contain("link").And.Contain("• raz").And.Contain("• dwa").And.Contain("A B");
            text.Should().NotContain("alert").And.NotContain("evil.example").And.NotContain("color:red").And.NotContain("hidden").And.NotContain("<");
        }

        [Fact]
        public void PdfDocument_EmptyDocumentStillProducesAValidFile()
        {
            var document = new PdfDocument(new PdfDocumentOptions());
            document.Paragraph("No messages in this export.");
            using var buffer = new MemoryStream();
            document.Save(buffer);

            AssertValidStructure(buffer.ToArray());
            PdfReading.Parse(buffer.ToArray()).AllText.Should().Contain("No messages in this export.");
        }

        [Fact]
        public void PdfDocument_SubsetFontIsMuchSmallerThanTheFullFont()
        {
            var document = new PdfDocument(new PdfDocumentOptions { PageNumbers = false });
            document.Paragraph("abc");
            using var buffer = new MemoryStream();
            document.Save(buffer);

            buffer.Length.Should().BeLessThan(60_000, "osadzony jest tylko podzbiór używanych glifów");
        }
    }
}
