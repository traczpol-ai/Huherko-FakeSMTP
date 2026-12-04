using System.IO;
using AwesomeAssertions;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Rnwood.Smtp4dev.Server.Settings;
using Rnwood.Smtp4dev.Service;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.Hosting
{
    /// <summary>
    /// Etap 10b (ADR-028): ścieżka edytowalnych ustawień respektuje --baseappdatapath i --nousersettings
    /// (upstream je ignorował, a POST /api/server zapisywał do %APPDATA%/smtp4dev, którego proces nie czytał).
    /// </summary>
    public class HostingEnvironmentHelperTests
    {
        private static HostingEnvironmentHelper Create(CommandLineOptions options) =>
            new(Substitute.For<IHostEnvironment>(), new TestOptionsMonitor<ServerOptions>(new ServerOptions()), options);

        [Fact]
        public void BaseAppDataPath_IsUsedForEditableSettings()
        {
            string dir = Path.Combine(Path.GetTempPath(), "smtp4dev-hosting-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var helper = Create(new CommandLineOptions { BaseAppDataPath = dir, NoUserSettings = true });
                helper.GetEditableSettingsFilePath().Should().Be(Path.Join(dir, "appsettings.json"));
                helper.SettingsAreEditable.Should().BeTrue();
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void NoUserSettings_MeansNoEditableSettings()
        {
            var helper = Create(new CommandLineOptions { NoUserSettings = true });
            helper.GetEditableSettingsFilePath().Should().BeNull();
            helper.SettingsAreEditable.Should().BeFalse();
        }
    }
}
