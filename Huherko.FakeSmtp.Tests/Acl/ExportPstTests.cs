using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Export.Pst;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// ADR-064: eksport PST (własny zapis formatu [MS-PST], Unicode). Struktura jest sprawdzana tutaj, a pliki trafiają też do kroku CI,
    /// który odczytuje je biblioteką libpff (tools/verify-pst.py). Otwarcia w programie Outlook nie sprawdzano.
    /// </summary>
    public class ExportPstTests : IDisposable
    {
        private readonly AclWorld world = new();
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-exportpst-" + Guid.NewGuid().ToString("N"));
        private readonly ExportQueue queue = new();
        private readonly ServerOptions serverOptions = new() { ExportMaxMessages = 5000, ExportRetentionHours = 24 };
        private AppUser alice;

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
            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)(ExportFormats.Eml | ExportFormats.Pst));
        }

        private async Task<(ExportJobView Job, byte[] File)> RunJob(ExportJobRequest request)
        {
            var result = await Service(alice).CreateAsync(alice.Id, request);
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

        private static byte[] Random(int size)
        {
            var bytes = new byte[size];
            new Random(size).NextBytes(bytes);
            return bytes;
        }

        /// <summary>Niezależny od generatora przegląd struktury PST: nagłówek, CRC, strony B-drzew, bloki i ich indeks.</summary>
        private sealed class PstInspector
        {
            private readonly byte[] file;

            public PstInspector(byte[] file)
            {
                this.file = file;
            }

            public List<(uint Nid, ulong Data, ulong Sub, uint Parent)> Nodes { get; } = new();

            public Dictionary<ulong, (long Ib, int Cb)> Blocks { get; } = new();

            public List<string> Problems { get; } = new();

            private uint U32(long o) => BitConverter.ToUInt32(file, (int)o);

            private ulong U64(long o) => BitConverter.ToUInt64(file, (int)o);

            private ushort U16(long o) => BitConverter.ToUInt16(file, (int)o);

            private void Expect(bool condition, string message)
            {
                if (!condition)
                {
                    Problems.Add(message);
                }
            }

            public void Inspect()
            {
                Expect(U32(0) == 0x4E444221, "header magic");
                Expect(U16(8) == 0x4D53, "client magic");
                Expect(U16(10) == 23, "Unicode version");
                Expect(U32(4) == PstCodec.Crc32(file, 8, 471), "partial header CRC");
                Expect(U32(524) == PstCodec.Crc32(file, 8, 516), "full header CRC");
                Expect(file[512] == 0x80 && file[513] == 0, "sentinel and no encryption");
                Expect((long)U64(184) == file.Length, "end of file in the header matches the file size");
                Expect((file.Length - 0x4400) % 0x3E000 == 0, "file is a whole number of allocation map ranges");

                ulong nbtBid = U64(180 + 36);
                long nbtIb = (long)U64(180 + 44);
                ulong bbtBid = U64(180 + 52);
                long bbtIb = (long)U64(180 + 60);
                WalkBlocks(bbtBid, bbtIb);
                WalkNodes(nbtBid, nbtIb);
                foreach (var block in Blocks)
                {
                    long ib = block.Value.Ib;
                    int size = (block.Value.Cb + 16 + 63) / 64 * 64;
                    Expect(ib % 64 == 0, "block alignment");
                    Expect(U16(ib + size - 16) == block.Value.Cb, "block size in trailer");
                    Expect(U64(ib + size - 8) == block.Key, "block id in trailer");
                    Expect(U16(ib + size - 14) == PstCodec.Signature((ulong)ib, block.Key), "block signature");
                    Expect(U32(ib + size - 12) == PstCodec.Crc32(file, (int)ib, block.Value.Cb), "block CRC");
                }

                foreach (var node in Nodes)
                {
                    Expect(Blocks.ContainsKey(node.Data), "node " + node.Nid + " data block exists");
                    Expect(node.Sub == 0 || Blocks.ContainsKey(node.Sub), "node " + node.Nid + " sub-node block exists");
                }

                long k = (file.Length - 0x4400) / 0x3E000;
                for (long i = 0; i < k; i++)
                {
                    long a = 0x4400 + i * 0x3E000;
                    Expect(file[a + 496] == 0x84 && file[a + 497] == 0x84, "allocation map page type");
                    Expect(U64(a + 504) == (ulong)a, "allocation map page id");
                    Expect(U32(a + 500) == PstCodec.Crc32(file, (int)a, 496), "allocation map CRC");
                }
            }

            private void WalkPage(long ib, ulong bid, byte pageType, Action<long, int> leaf, int expectedLevel = -1)
            {
                Expect(file[ib + 496] == pageType && file[ib + 497] == pageType, "page type at " + ib);
                Expect(U64(ib + 504) == bid, "page id at " + ib);
                Expect(U16(ib + 498) == PstCodec.Signature((ulong)ib, bid), "page signature at " + ib);
                Expect(U32(ib + 500) == PstCodec.Crc32(file, (int)ib, 496), "page CRC at " + ib);
                int count = file[ib + 488];
                int entrySize = file[ib + 490];
                int level = file[ib + 491];
                Expect(expectedLevel < 0 || level == expectedLevel, "tree level");
                for (int i = 0; i < count; i++)
                {
                    long entry = ib + i * entrySize;
                    if (level == 0)
                    {
                        leaf(entry, entrySize);
                    }
                    else
                    {
                        WalkPage((long)U64(entry + 16), U64(entry + 8), pageType, leaf, level - 1);
                    }
                }
            }

            private void WalkBlocks(ulong bid, long ib) => WalkPage(ib, bid, 0x80, (e, _) => Blocks[U64(e)] = ((long)U64(e + 8), U16(e + 16)));

            private void WalkNodes(ulong bid, long ib) => WalkPage(ib, bid, 0x81, (e, _) => Nodes.Add(((uint)U64(e), U64(e + 8), U64(e + 16), U32(e + 24))));
        }

        private static byte[] OnlyPst(byte[] file)
        {
            if (file[0] == 0x21)
            {
                return file;
            }

            throw new InvalidOperationException("The export is not a single PST file.");
        }

        private static PstInspector Inspect(byte[] pst)
        {
            var inspector = new PstInspector(OnlyPst(pst));
            inspector.Inspect();
            return inspector;
        }

        private sealed class Expected
        {
            public string Subject { get; init; }

            public string Html { get; init; }

            public string[] To { get; init; } = Array.Empty<string>();

            public string[] Cc { get; init; } = Array.Empty<string>();

            public List<(string Name, byte[] Data)> Attachments { get; init; } = new();
        }

        private static object Describe(Expected e) => new
        {
            subject = e.Subject,
            sender = "sender@sender.example",
            body = "Body of " + e.Subject,
            html = e.Html ?? "<html><body>" + e.Subject + "</body></html>",
            recipients = (e.To.Length > 0 ? e.To.Length : 1) + e.Cc.Length,
            read = false,
            attachments = e.Attachments.Select(a => new { name = a.Name, size = a.Data.Length, sha256 = Convert.ToHexString(SHA256.HashData(a.Data)).ToLowerInvariant() })
                .OrderBy(a => a.name, StringComparer.Ordinal).ThenBy(a => a.sha256, StringComparer.Ordinal).ToArray(),
        };

        /// <summary>Zapisuje plik i opis oczekiwanej zawartości dla kroku CI z libpff (tylko gdy ustawiono PST_SAMPLE_DIR).</summary>
        private static void WriteSample(string name, byte[] pst, Dictionary<string, List<Expected>> folders)
        {
            string directory = Environment.GetEnvironmentVariable("PST_SAMPLE_DIR");
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, name + ".pst"), pst);
            var json = new { folders = folders.ToDictionary(f => f.Key, f => f.Value.Select(Describe).ToArray()) };
            File.WriteAllText(Path.Combine(directory, name + ".expected.json"), JsonSerializer.Serialize(json), new UTF8Encoding(false));
        }

        private Task<Guid> Add(Expected e, string recipient = "alice@example.com") => world.AddMessage(new TestMessageSpec
        {
            Subject = e.Subject,
            Recipients = new[] { recipient },
            HeaderTo = e.To.Length > 0 ? e.To : null,
            Cc = e.Cc.Length > 0 ? e.Cc : null,
            HtmlBody = e.Html ?? "<html><body>" + e.Subject + "</body></html>",
            Attachments = e.Attachments.Select(a => (a.Name, "application/octet-stream", a.Data)).ToArray(),
        });

        [Fact]
        public async Task Pst_ContainsFoldersMessagesAttachmentsAndRecipients_AndHasAValidStructure()
        {
            Seed();
            var inbox = new List<Expected>
            {
                new() { Subject = "Zażółć gęślą jaźń", Html = "<p>Treść ąę</p>", To = new[] { "alice@example.com", "bob@example.com" }, Cc = new[] { "carol@example.com" },
                        Attachments = { ("raport zażółć.pdf", Random(20000)), ("a.txt", Encoding.ASCII.GetBytes("hello")), ("duży.bin", Random(300_000)) } },
                new() { Subject = "Faktura 42" },
            };
            var alfa = new List<Expected> { new() { Subject = "W podfolderze" } };
            var ids = new List<Guid>();
            foreach (Expected e in inbox)
            {
                ids.Add(await Add(e));
            }

            Guid inSub = await Add(alfa[0]);
            var context = world.NewContext();
            var svc = new UserFolderService(context, new MessageAccessService(context));
            UserFolderView project = (await svc.CreateAsync(alice.Id, null, "Projekty")).Folder;
            UserFolderView sub = (await svc.CreateAsync(alice.Id, project.Id, "Alfa")).Folder;
            var principal = await new MessageAccessService(world.NewContext()).GetPrincipalAsync(alice.Id);
            await svc.MoveAsync(principal, new[] { inSub }, sub.Id, copy: false);
            ids.Add(inSub);

            var (job, file) = await RunJob(new ExportJobRequest { Format = "pst", Mode = "selected", MessageIds = ids.ToArray() });

            job.Status.Should().Be("Completed", string.Join(";", job.Messages));
            job.FileName.Should().EndWith(".pst");
            job.ProcessedCount.Should().Be(3);
            PstInspector inspector = Inspect(file);
            inspector.Problems.Should().BeEmpty();
            inspector.Nodes.Select(n => n.Nid).Should().Contain(new uint[] { 0x21, 0x61, 0x122 }, "magazyn wiadomości, mapa nazw i folder główny");
            inspector.Nodes.Count(n => (n.Nid & 0x1F) == 4).Should().Be(3, "trzy węzły wiadomości");
            inspector.Nodes.Count(n => (n.Nid & 0x1F) == 2).Should().Be(6, "folder główny, górny, Deleted Items, Inbox, Projekty i Alfa");
            WriteSample("sample", file, new Dictionary<string, List<Expected>> { ["Inbox"] = inbox, ["Projekty/Alfa"] = alfa });
        }

        [Fact]
        public async Task Pst_WithManyMessagesAndALargeAttachment_HasAValidStructure()
        {
            Seed();
            var many = new List<Expected>();
            var ids = new List<Guid>();
            for (int i = 0; i < 1200; i++)
            {
                var e = new Expected { Subject = "Wiadomość " + i.ToString("D5") };
                many.Add(e);
                ids.Add(await Add(e));
            }

            var big = new Expected { Subject = "Duży załącznik", Attachments = { ("duży.bin", Random(9_000_000)) } };
            ids.Add(await Add(big));
            many.Add(big);

            var (job, file) = await RunJob(new ExportJobRequest { Format = "pst", Mode = "selected", MessageIds = ids.ToArray() });

            job.Status.Should().Be("Completed", string.Join(";", job.Messages));
            job.ProcessedCount.Should().Be(1201);
            PstInspector inspector = Inspect(file);
            inspector.Problems.Should().BeEmpty();
            inspector.Nodes.Count(n => (n.Nid & 0x1F) == 4).Should().Be(1201);
            WriteSample("many", file, new Dictionary<string, List<Expected>> { ["Inbox"] = many });
        }

        [Fact]
        public async Task Pst_IsSplitIntoSeveralFilesInAZip_WhenItGrowsBeyondTheConfiguredSize()
        {
            Seed();
            var ids = new List<Guid>();
            ids.Add(await Add(new Expected { Subject = "Pierwsza duża", Attachments = { ("a.bin", Random(26_000_000)) } }));
            ids.Add(await Add(new Expected { Subject = "Druga duża", Attachments = { ("b.bin", Random(26_000_001)) } }));
            ids.Add(await Add(new Expected { Subject = "Mała" }));

            var (job, file) = await RunJob(new ExportJobRequest { Format = "pst", Mode = "selected", MessageIds = ids.ToArray(), Options = new Dictionary<string, string> { ["pstMaxSizeMb"] = "50" } });

            job.Status.Should().Be("Completed", string.Join(";", job.Messages));
            job.FileName.Should().EndWith(".zip");
            job.Messages.Should().Contain(m => m.Contains("split into 2 PST files"));
            using var zip = new ZipArchive(new MemoryStream(file));
            zip.Entries.Select(e => e.FullName).Should().Equal("export-part1.pst", "export-part2.pst");
            int messages = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                PstInspector inspector = Inspect(buffer.ToArray());
                inspector.Problems.Should().BeEmpty();
                messages += inspector.Nodes.Count(n => (n.Nid & 0x1F) == 4);
            }

            messages.Should().Be(3);
        }

        [Fact]
        public async Task Pst_PermissionIsRequired_AndTemporaryFilesAreRemoved()
        {
            Seed();
            Guid id = await Add(new Expected { Subject = "Uprawnienia" });
            var (job, _) = await RunJob(new ExportJobRequest { Format = "pst", Mode = "selected", MessageIds = new[] { id } });
            job.Status.Should().Be("Completed");
            Directory.GetFiles(dir).Select(Path.GetFileName).Should().OnlyContain(n => n.EndsWith(".bin"), "pliki robocze .pstN znikają po eksporcie");

            world.UpdateUser(alice.Id, u => u.ExportFormats = (int)ExportFormats.Eml);
            var denied = await Service(alice).CreateAsync(alice.Id, new ExportJobRequest { Format = "pst", Mode = "selected", MessageIds = new[] { id } });
            denied.Outcome.Should().Be(ExportServiceOutcome.Forbidden);
        }

        [Fact]
        public void PstOptions_AreValidated()
        {
            Seed();
            var invalid = Service(alice).CreateAsync(alice.Id, new ExportJobRequest { Format = "pst", Mode = "all", Options = new Dictionary<string, string> { ["pstMaxSizeMb"] = "5" } }).GetAwaiter().GetResult();
            invalid.Outcome.Should().Be(ExportServiceOutcome.Invalid);
        }

        [Fact]
        public void PstCodec_MatchesTheDocumentedPrimitives()
        {
            PstCodec.Crc32(new byte[0], 0, 0).Should().Be(0u);
            PstCodec.Nid(2, 0x401).Should().Be(0x8022u, "przykładowy identyfikator folderu z dokumentacji formatu");
            PstCodec.FileTime(new DateTime(1601, 1, 2, 0, 0, 0, DateTimeKind.Utc)).Should().Be(864_000_000_000L);
            PstCodec.Signature(0x4400, 0x4400).Should().Be(0);
        }
    }
}
