using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Diagnostics;
using Huherko.FakeSmtp.Server.FileLog;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Retention;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.Identity;
using Huherko.FakeSmtp.Tests.Server.Listeners;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.FileLog
{
    /// <summary>ADR-093: the settings of the log files over the API and in the settings file, and the warnings in Diagnostics.</summary>
    public sealed class FileLogSettingsApiTests : IDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("filelog-api-").FullName;

        private string SettingsPath => Path.Combine(directory, "appsettings.json");

        public void Dispose() => Directory.Delete(directory, true);

        private async Task<ServerController> CreateAsync(int role = Role.AdministratorId)
        {
            ServerOptions options = ListenerTestPorts.Options(ListenerTestPorts.Free());
            options.FileLogDirectory = Path.Combine(directory, "logs");
            var monitor = new TestOptionsMonitor<ServerOptions>(options);
            var addresses = new FakeLocalAddresses();
            var store = new InMemoryListenerStore();
            await store.ListAsync();
            string defaults = Path.Combine(directory, "defaults.json");
            await File.WriteAllTextAsync(defaults, """{"ServerOptions":{},"RelayOptions":{},"DesktopOptions":{}}""");
            var hosting = Substitute.For<IHostingEnvironmentHelper>();
            hosting.SettingsAreEditable.Returns(true);
            hosting.GetDefaultSettingsFilePath().Returns(defaults);
            hosting.GetEditableSettingsFilePath().Returns(SettingsPath);
            var smtp = Substitute.For<IFakeSmtpServer>();
            smtp.IsRunning.Returns(true);
            var controller = new ServerController(smtp, imapServer: null, pop3Server: null, monitor,
                new TestOptionsMonitor<RelayOptions>(new RelayOptions()), new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()),
                CommandLineParser.TryParseCommandLine(Array.Empty<string>(), false), new CommandLineOptions(), hosting,
                new ListenerManager(store, monitor, new ListenerValidator(addresses), addresses));
            var user = new AppUser { UserName = "someone", NormalizedUserName = "SOMEONE", RoleId = role };
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AppAuth.CreatePrincipal(user) } };
            return controller;
        }

        /// <summary>Saves and returns the ServerOptions of the written file. The servers are not part of this test, so their absence after the save is fine.</summary>
        private JsonElement Save(ServerController controller, ApiModel.Server update)
        {
            try
            {
                controller.UpdateServer(update).Should().NotBeOfType<BadRequestObjectResult>();
            }
            catch (NullReferenceException)
            {
                // imapServer: null, reached only after the settings file was written
            }

            return JsonDocument.Parse(File.ReadAllText(SettingsPath)).RootElement.GetProperty("ServerOptions");
        }

        [Fact]
        public async Task DefaultsAreOff_AndShownToTheAdministrator()
        {
            ApiModel.Server server = (await CreateAsync()).GetServer();

            server.FileLogEnabled.Should().BeFalse();
            server.FileLogFormat.Should().Be("Json");
            server.FileLogDirectory.Should().Be(Path.Combine(directory, "logs"));
            (server.FileLogRetentionDays, server.FileLogMaxFileSizeMb, server.FileLogMaxTotalSizeMb).Should().Be((30, 50, 1024));
        }

        [Fact]
        public async Task TheFolderIsHiddenFromAnOrdinaryUser()
        {
            (await CreateAsync(Role.UserId)).GetServer().FileLogDirectory.Should().BeNull();
        }

        [Fact]
        public async Task ChangedValuesAreSaved_AndNotTheFolder()
        {
            ServerController controller = await CreateAsync();
            ApiModel.Server update = controller.GetServer();
            update.FileLogEnabled = true;
            update.FileLogFormat = "Gelf";
            update.FileLogRetentionDays = 7;
            update.FileLogMaxFileSizeMb = 10;
            update.FileLogMaxTotalSizeMb = 100;

            JsonElement saved = Save(controller, update);

            saved.GetProperty("FileLogEnabled").GetBoolean().Should().BeTrue();
            saved.GetProperty("FileLogFormat").ToString().Should().BeOneOf("Gelf", ((int)FileLogFormat.Gelf).ToString());
            saved.GetProperty("FileLogRetentionDays").GetInt32().Should().Be(7);
            saved.GetProperty("FileLogMaxFileSizeMb").GetInt32().Should().Be(10);
            saved.GetProperty("FileLogMaxTotalSizeMb").GetInt32().Should().Be(100);
        }

        [Fact]
        public async Task AnOlderClientWithoutTheseFields_ChangesNothing()
        {
            ServerController controller = await CreateAsync();
            ApiModel.Server update = controller.GetServer();
            update.FileLogEnabled = null;
            update.FileLogFormat = null;
            update.FileLogDirectory = null;
            update.FileLogRetentionDays = update.FileLogMaxFileSizeMb = update.FileLogMaxTotalSizeMb = null;

            JsonElement saved = Save(controller, update);

            saved.EnumerateObject().Where(p => p.Name.StartsWith("FileLog", StringComparison.Ordinal) && p.Value.ValueKind != JsonValueKind.Null)
                .Select(p => p.Name).Should().BeSubsetOf(["FileLogDirectory"]);
        }

        public static TheoryData<string, Action<ApiModel.Server>> Refused => new()
        {
            { "format", s => s.FileLogFormat = "Xml" },
            { "a number as the format", s => s.FileLogFormat = "2" },
            { "letter case", s => s.FileLogFormat = "json " },
            { "no days", s => s.FileLogRetentionDays = 0 },
            { "too many days", s => s.FileLogRetentionDays = 3651 },
            { "empty files", s => s.FileLogMaxFileSizeMb = 0 },
            { "file too large", s => s.FileLogMaxFileSizeMb = 1025 },
            { "total below one file", s => s.FileLogMaxTotalSizeMb = 49 },
            { "folder", s => s.FileLogDirectory = "/etc" },
        };

        [Theory]
        [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
        public async Task WrongValuesAreRefused_AndNothingIsSaved(string what, Action<ApiModel.Server> change)
        {
            ServerController controller = await CreateAsync();
            ApiModel.Server update = controller.GetServer();
            change(update);

            controller.UpdateServer(update).Should().BeOfType<BadRequestObjectResult>(what).Which.Value.Should().BeOfType<string>()
                .Which.Should().MatchRegex("(?i)log ?file|filelog");
            File.Exists(SettingsPath).Should().BeFalse();
        }

        [Fact]
        public async Task DiagnosticsWarnAboutFilesThatCannotBeWritten()
        {
            using var world = new AclWorld();
            string blocked = Path.Combine(directory, "blocked");
            await File.WriteAllTextAsync(blocked, "a file where the folder should be");
            var options = new TestOptionsMonitor<ServerOptions>(new ServerOptions { FileLogEnabled = true, FileLogDirectory = blocked });
            using var files = new FileLogService(options, null, TimeProvider.System);
            files.Write(FileLogRecord.Marker("test", "x", FileLogSeverity.Information, DateTime.UtcNow)); // not started: written at once

            using var context = world.NewContext();
            DiagnosticsReport report = await new DiagnosticsService(context, options, new TestOptionsMonitor<RelayOptions>(new RelayOptions()),
                new RetentionStatus(), world.AuditLogFor(), fileLog: files).GetReportAsync(CancellationToken.None);

            report.FileLog.Enabled.Should().BeTrue();
            report.FileLog.EventsDropped.Should().Be(1);
            report.Warnings.Should().Contain(w => w.StartsWith("Log files cannot be written"))
                .And.Contain(w => w.StartsWith("1 event(s) since start are missing"));
        }
    }
}
