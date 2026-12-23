using System;
using System.IO;
using System.Text.Json;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Huherko.FakeSmtp.Tests.CommandLine
{
    /// <summary>Release 1.1.0: settings and database problems that only showed up as warnings or as an option without effect.</summary>
    public class StartupSettingsAndDatabaseTests
    {
        [Fact]
        public void ShippedSettingsFile_HasTheDesktopSectionThatTheProgramReads()
        {
            var shipped = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();

            shipped["DesktopOptions:MinimiseToTrayIcon"].Should().Be("False");
            shipped.GetSection("DesktopSettings").Exists().Should().BeFalse("nothing reads a section with this name");
        }

        [Fact]
        public void MinimiseToTrayIcon_IsReadFromAndWrittenToTheSettingsFile()
        {
            string json = JsonSerializer.Serialize(new { DesktopOptions = new DesktopOptionsSource { MinimiseToTrayIcon = true } });

            var section = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("DesktopOptions");

            section.Get<DesktopOptionsSource>().MinimiseToTrayIcon.Should().BeTrue();
            section.Get<DesktopOptions>().MinimiseToTrayIcon.Should().BeTrue();
        }

        [Fact]
        public void Model_IsEqualToTheMigrations()
        {
            using var context = new FakeSmtpDbContext(new DbContextOptionsBuilder<FakeSmtpDbContext>().UseSqlite("Data Source=:memory:").Options);

            context.Database.HasPendingModelChanges().Should().BeFalse("a change of the model needs a migration");
        }

        [Theory]
        [InlineData(11, true)]
        [InlineData(26, true)]
        [InlineData(5, false)]
        public void DamagedDatabase_IsRecognised_AndExplained(int sqliteError, bool damaged)
        {
            var error = new SqliteException("SQLite Error: 'database disk image is malformed'.", sqliteError);

            DatabaseFileException.IsDamage(error).Should().Be(damaged);
            new DatabaseFileException("/data/app.db", error).Message.Should().Contain("/data/app.db").And.Contain("backup");
        }

        [Fact]
        public void LogText_KeepsClientTextOnOneLine()
        {
            LogText.SingleLine("a\r\n[ERR] forged").Should().Be("a  [ERR] forged");
            LogText.SingleLine(null).Should().BeNull();
        }
    }
}
