using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.FileLog;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Microsoft.Extensions.Options;
using Serilog;
using Xunit;

namespace Huherko.FakeSmtp.Tests.FileLog
{
    /// <summary>ADR-093: writing, moving to the archive, limits, switching on and off, and disk problems.</summary>
    public sealed class FileLogServiceTests : IDisposable
    {
        private sealed class Monitor(ServerOptions value) : IOptionsMonitor<ServerOptions>
        {
            private Action<ServerOptions, string> listeners;

            public ServerOptions CurrentValue { get; private set; } = value;

            public ServerOptions Get(string name) => CurrentValue;

            public IDisposable OnChange(Action<ServerOptions, string> listener)
            {
                listeners += listener;
                return null;
            }

            public void Set(ServerOptions options)
            {
                CurrentValue = options;
                listeners?.Invoke(options, null);
            }
        }

        private sealed class Clock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

            public override DateTimeOffset GetUtcNow() => Now;
        }

        private readonly string directory = Path.Combine(Path.GetTempPath(), "filelog-" + Guid.NewGuid().ToString("N"));
        private readonly Clock clock = new();
        private readonly Monitor monitor;
        private readonly List<FileLogService> services = new();

        public FileLogServiceTests()
        {
            monitor = new Monitor(new ServerOptions { FileLogEnabled = true, FileLogDirectory = directory, FileLogMaxFileSizeMb = 1 });
        }

        public void Dispose()
        {
            services.ForEach(s => s.Dispose());
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
            else if (File.Exists(directory))
            {
                File.Delete(directory);
            }
        }

        private FileLogService Create(ServerLogService serverLog = null)
        {
            var service = new FileLogService(monitor, serverLog, clock)
            {
                MaintenanceInterval = TimeSpan.FromMilliseconds(50), BatchDelay = TimeSpan.FromMilliseconds(1), RetryDelay = TimeSpan.FromMilliseconds(20),
            };
            services.Add(service);
            return service;
        }

        private static FileLogRecord Event(string message, string log = FileLogNames.Audit, string action = "auth.logout") =>
            new() { TimestampUtc = DateTime.UtcNow, Log = log, Action = action, Message = message };

        private string Active(string log = FileLogNames.Audit, string extension = "json") => Path.Combine(directory, $"fakesmtp-{log}.{extension}");

        private string[] Archive() => Directory.Exists(Path.Combine(directory, "archive"))
            ? Directory.GetFiles(Path.Combine(directory, "archive")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray() : [];

        private static List<string> Messages(string path) => File.ReadAllLines(path)
            .Select(l => JsonDocument.Parse(l).RootElement.GetProperty("message").GetString()).ToList();

        private static async Task Eventually(Func<bool> condition, string because)
        {
            for (int i = 0; i < 500 && !condition(); i++)
            {
                await Task.Delay(20);
            }

            condition().Should().BeTrue(because);
        }

        private void PutArchive(string name, int bytes)
        {
            Directory.CreateDirectory(Path.Combine(directory, "archive"));
            File.WriteAllBytes(Path.Combine(directory, "archive", name), new byte[bytes]);
        }

        [Fact]
        public async Task ANewFormat_GetsItsFilesAtOnce_AlsoWhenNothingIsLogged()
        {
            FileLogService service = Create();
            service.MaintenanceInterval = TimeSpan.FromHours(1);
            await service.StartAsync(CancellationToken.None);
            await Eventually(() => File.Exists(Active()), "the files are created at the start");
            await Task.Delay(200); // the background task waits for events again

            foreach (FileLogFormat format in new[] { FileLogFormat.Leef, FileLogFormat.Cef })
            {
                monitor.Set(monitor.CurrentValue with { FileLogFormat = format });
                await Eventually(() => FileLogNames.All.All(log => File.Exists(Active(log, FileLogFormatter.Extension(format)))),
                    "a collector needs the files before the first event");
            }

            await service.StopAsync(CancellationToken.None);
        }

        [Fact]
        public async Task Events_AreWrittenInOrder_AndNothingIsLostWhenTheApplicationStops()
        {
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            for (int i = 0; i < 5000; i++)
            {
                service.Write(Event("m" + i, i % 2 == 0 ? FileLogNames.Audit : FileLogNames.Read));
            }

            await service.StopAsync(CancellationToken.None);
            service.Write(Event("after the stop"));

            Messages(Active()).Should().Equal(Enumerable.Range(0, 5000).Where(i => i % 2 == 0).Select(i => "m" + i).Append("after the stop"));
            Messages(Active(FileLogNames.Read)).Should().HaveCount(2500);
            service.GetStatus().EventsWritten.Should().Be(5001);
            service.GetStatus().EventsDropped.Should().Be(0);
        }

        [Fact]
        public void BeforeTheStart_AsInTheCommandLineTools_AnEventIsWrittenAtOnce()
        {
            Create().Write(Event("cli"));
            Messages(Active()).Should().Equal("cli");
        }

        [Fact]
        public async Task SwitchedOff_NothingIsCreated()
        {
            monitor.Set(monitor.CurrentValue with { FileLogEnabled = false });
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            service.Write(Event("x"));
            await Task.Delay(200);
            await service.StopAsync(CancellationToken.None);

            Directory.Exists(directory).Should().BeFalse();
        }

        [Fact]
        public async Task AtTheStart_EveryLogHasAnEmptyFile_SoThatACollectorSeesTheFirstEvent()
        {
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            await Eventually(() => FileLogNames.All.All(l => File.Exists(Active(l))), "all files exist");
            await service.StopAsync(CancellationToken.None);
        }

        [Fact]
        public async Task ServerLog_StartsWithTheLinesFromBeforeTheStart_WithoutRepeating()
        {
            var serverLog = new ServerLogService();
            using var logger = new LoggerConfiguration().WriteTo.Sink(serverLog).CreateLogger();
            logger.Information("before");
            FileLogService service = Create(serverLog);
            await service.StartAsync(CancellationToken.None);
            Parallel.For(0, 200, i => logger.Information("line {i}", i));
            logger.Error(new InvalidOperationException("boom"), "failed");
            await service.StopAsync(CancellationToken.None);

            List<string> messages = Messages(Active(FileLogNames.Server));
            messages.Should().HaveCount(202).And.OnlyHaveUniqueItems().And.StartWith("before").And.EndWith("failed");
            JsonDocument.Parse(File.ReadAllLines(Active(FileLogNames.Server)).Last()).RootElement.GetProperty("exception").GetString().Should().Contain("boom");
        }

        [Fact]
        public async Task SwitchingOnAndOff_LeavesAMark_AndTheChangeItselfIsStillRecorded()
        {
            monitor.Set(monitor.CurrentValue with { FileLogEnabled = false });
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            service.Write(Event("not written"));
            monitor.Set(monitor.CurrentValue with { FileLogEnabled = true });
            service.Write(Event("written"));
            monitor.Set(monitor.CurrentValue with { FileLogEnabled = false });
            service.Write(Event("not written"));
            service.Write(Event("settings changed", action: AuditActions.SettingsUpdated));
            clock.Now = clock.Now.AddMinutes(1);
            service.Write(Event("settings changed later", action: AuditActions.SettingsUpdated));
            await service.StopAsync(CancellationToken.None);

            Messages(Active()).Should().Equal("written", "settings changed");
            File.ReadAllLines(Active(FileLogNames.Server)).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("event_action").GetString())
                .Should().Equal("file_log.enabled", "file_log.disabled");
        }

        [Fact]
        public void AFullFile_MovesToTheArchive_AndNoEventIsSplitOrLost()
        {
            FileLogService service = Create();
            string text = new('x', 10_000);
            for (int i = 0; i < 250; i++)
            {
                service.Write(Event($"{i:000}{text}"));
            }

            string day = clock.Now.UtcDateTime.ToString("yyyy-MM-dd");
            Archive().Should().Equal($"fakesmtp-audit-{day}.001.json", $"fakesmtp-audit-{day}.002.json");
            var all = Archive().Select(a => Path.Combine(directory, "archive", a)).Append(Active()).ToList();
            all.Should().OnlyContain(f => new FileInfo(f).Length <= 1024 * 1024);
            all.SelectMany(Messages).Select(m => int.Parse(m[..3])).Should().Equal(Enumerable.Range(0, 250));
        }

        [Fact]
        public void ANewDay_StartsANewFile_NamedAfterTheDayOfItsEvents()
        {
            FileLogService service = Create();
            service.Write(Event("yesterday"));
            string day = File.GetLastWriteTimeUtc(Active()).ToString("yyyy-MM-dd");
            clock.Now = clock.Now.AddDays(1);
            service.Write(Event("today"));

            Archive().Should().Equal($"fakesmtp-audit-{day}.001.json");
            Messages(Path.Combine(directory, "archive", Archive()[0])).Should().Equal("yesterday");
            Messages(Active()).Should().Equal("today");
        }

        [Fact]
        public void Maintenance_ArchivesAQuietLogOfAnEarlierDay_AndLeavesAnEmptyFile()
        {
            FileLogService service = Create();
            service.Write(Event("x", FileLogNames.Csp));
            clock.Now = clock.Now.AddDays(1);
            service.Maintain();

            Archive().Should().ContainSingle().Which.Should().StartWith("fakesmtp-csp-");
            new FileInfo(Active(FileLogNames.Csp)).Length.Should().Be(0);
        }

        [Fact]
        public void Retention_DeletesByAge_ButOnlyFilesOfThisProgram()
        {
            string old = clock.Now.UtcDateTime.AddDays(-31).ToString("yyyy-MM-dd"), kept = clock.Now.UtcDateTime.AddDays(-30).ToString("yyyy-MM-dd");
            PutArchive($"fakesmtp-audit-{old}.001.json", 10);
            PutArchive($"fakesmtp-audit-{old}.001.cef.log", 10);
            PutArchive($"fakesmtp-audit-{kept}.001.json", 10);
            PutArchive($"fakesmtp-audit-{old}.001.json.bak", 10);
            PutArchive($"fakesmtp-other-{old}.001.json", 10);
            PutArchive("notes.txt", 10);

            Create().Maintain();

            Archive().Should().BeEquivalentTo($"fakesmtp-audit-{kept}.001.json", $"fakesmtp-audit-{old}.001.json.bak", $"fakesmtp-other-{old}.001.json", "notes.txt");
        }

        [Fact]
        public void DiskSpace_DeletesTheOldestFirst_AcrossAllLogs()
        {
            monitor.Set(monitor.CurrentValue with { FileLogMaxTotalSizeMb = 2 });
            string Day(int ago) => clock.Now.UtcDateTime.AddDays(-ago).ToString("yyyy-MM-dd");
            PutArchive($"fakesmtp-server-{Day(3)}.001.json", 1_000_000);
            PutArchive($"fakesmtp-audit-{Day(2)}.001.json", 1_000_000);
            PutArchive($"fakesmtp-server-{Day(1)}.001.json", 1_000_000);

            Create().Maintain();

            Archive().Should().Equal($"fakesmtp-audit-{Day(2)}.001.json", $"fakesmtp-server-{Day(1)}.001.json");
        }

        [Fact]
        public void Retention_AlsoWorksWhileSwitchedOff()
        {
            PutArchive("fakesmtp-audit-2020-01-01.001.json", 10);
            monitor.Set(monitor.CurrentValue with { FileLogEnabled = false });
            Create().Maintain();

            Archive().Should().BeEmpty();
            Directory.GetFiles(directory).Should().BeEmpty();
        }

        [Fact]
        public void AnotherFormat_HasItsOwnFile_AndEmptyFilesOfTheOldOneGoAway()
        {
            FileLogService service = Create();
            service.Maintain();
            service.Write(Event("json"));
            monitor.Set(monitor.CurrentValue with { FileLogFormat = FileLogFormat.Leef });
            service.Write(Event("leef"));
            service.Maintain();

            Messages(Active()).Should().Equal("json");
            File.ReadAllText(Active(extension: "leef.log")).Should().StartWith("LEEF:2.0|").And.Contain("msg=leef");
            Directory.GetFiles(directory, "*.json").Should().Equal(Active());
        }

        [Fact]
        public async Task ADiskProblem_IsReported_AndTheEventsAreWrittenWhenItIsOver()
        {
            await File.WriteAllTextAsync(directory, "a file where the folder should be");
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            service.Write(Event("waits"));
            await Eventually(() => service.GetStatus().Error != null, "the problem is visible in Diagnostics");

            File.Delete(directory);
            await Eventually(() => service.GetStatus().Error == null, "the problem is over");
            await service.StopAsync(CancellationToken.None);

            Messages(Active()).Should().Equal("waits");
            service.GetStatus().EventsDropped.Should().Be(0);
        }

        [Fact]
        public async Task AFullQueue_CountsWhatIsLost_AndSaysSoInTheFile()
        {
            await File.WriteAllTextAsync(directory, "x");
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            for (int i = 0; i < FileLogService.QueueCapacity + 5000; i++)
            {
                service.Write(Event("e"));
            }

            long lost = service.GetStatus().EventsDropped;
            lost.Should().BePositive();
            File.Delete(directory);
            await Eventually(() => File.Exists(Active(FileLogNames.Server)) && new FileInfo(Active(FileLogNames.Server)).Length > 0, "the loss is in the server log file");
            await service.StopAsync(CancellationToken.None);

            JsonElement mark = JsonDocument.Parse(File.ReadAllLines(Active(FileLogNames.Server))[0]).RootElement;
            mark.GetProperty("event_action").GetString().Should().Be("file_log.events_dropped");
            mark.GetProperty("detail_count").GetInt64().Should().Be(lost);
            Archive().Select(a => Path.Combine(directory, "archive", a)).Append(Active()).SelectMany(Messages)
                .Should().HaveCount(FileLogService.QueueCapacity + 5000 - (int)lost);
        }

        [Fact]
        public async Task ADiskProblemThatNeverEnds_DoesNotBlockTheStop()
        {
            await File.WriteAllTextAsync(directory, "x");
            FileLogService service = Create();
            await service.StartAsync(CancellationToken.None);
            service.Write(Event("e"));
            await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            service.GetStatus().EventsDropped.Should().Be(1);
        }

        [Fact]
        public void AReaderThatKeepsTheFileOpen_DoesNotStopWriting()
        {
            FileLogService service = Create();
            service.Write(Event("1"));
            using (new FileStream(Active(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                service.Write(Event("2"));
                clock.Now = clock.Now.AddDays(1);
                service.Write(Event("3"));
            }

            Archive().Select(a => Path.Combine(directory, "archive", a)).Append(Active()).SelectMany(Messages).Should().Equal("1", "2", "3");
        }

        [Fact]
        public void OnLinux_OtherUsersCannotReadTheFiles()
        {
            if (OperatingSystem.IsWindows())
            {
                return; // the folder inherits the permissions of the data directory
            }

            Create().Write(Event("x"));
            const UnixFileMode others = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            (File.GetUnixFileMode(Active()) & others).Should().Be(UnixFileMode.None);
            (File.GetUnixFileMode(directory) & others).Should().Be(UnixFileMode.None);
        }

        [Theory]
        [InlineData("Xml", 30, 50, 1024, "format")]
        [InlineData("json", 30, 50, 1024, "format")]
        [InlineData("1", 30, 50, 1024, "format")]
        [InlineData("Json", 0, 50, 1024, "retention")]
        [InlineData("Json", 3651, 50, 1024, "retention")]
        [InlineData("Json", 30, 0, 1024, "file size")]
        [InlineData("Json", 30, 1025, 2048, "file size")]
        [InlineData("Json", 30, 50, 49, "Disk space")]
        [InlineData("Json", 30, 50, 1000001, "Disk space")]
        public void InvalidSettings_AreRejected(string format, int days, int file, int total, string expected)
        {
            FileLogSettings.Validate(new ApiModel.Server { FileLogFormat = format, FileLogRetentionDays = days, FileLogMaxFileSizeMb = file, FileLogMaxTotalSizeMb = total })
                .Should().ContainEquivalentOf(expected);
        }

        [Fact]
        public void ValidSettings_AreAccepted_AndWrongValuesFromAFileAreClamped()
        {
            FileLogSettings.Validate(new ApiModel.Server { FileLogFormat = "Leef", FileLogRetentionDays = 1, FileLogMaxFileSizeMb = 1, FileLogMaxTotalSizeMb = 1 }).Should().BeNull();
            var wrong = new ServerOptions { FileLogRetentionDays = -5, FileLogMaxFileSizeMb = 0, FileLogMaxTotalSizeMb = -1 };
            FileLogSettings.Days(wrong).Should().Be(1);
            FileLogSettings.FileBytes(wrong).Should().Be(1024 * 1024);
            FileLogSettings.TotalBytes(wrong).Should().Be(1024 * 1024);
        }

        [Fact]
        public void AChangeOfTheLogFilesAlone_IsNoReasonToRestartTheMailServers()
        {
            var before = new ServerOptions { Port = 25 };
            (before with { FileLogEnabled = true, FileLogFormat = FileLogFormat.Cef, FileLogRetentionDays = 5 }).WithoutFileLog().Should().Be(before.WithoutFileLog());
            (before with { FileLogEnabled = true, Port = 26 }).WithoutFileLog().Should().NotBe(before.WithoutFileLog());
        }

        [Fact]
        public void ALineCutByACrash_DoesNotJoinTheNextEvent()
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Active(), "{\"message\":\"whole\"}\n{\"message\":\"cu");

            Create().Write(Event("after the crash")); // not started: written at once

            string[] lines = File.ReadAllLines(Active());
            lines.Should().HaveCount(3);
            lines[1].Should().Be("{\"message\":\"cu");
            JsonDocument.Parse(lines[2]).RootElement.GetProperty("message").GetString().Should().Be("after the crash");
        }
    }
}
