using System;
using System.IO;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Html;
using Huherko.FakeSmtp.Service;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>RA-009: CSP violations are kept in a downloadable file next to the settings file.</summary>
    public class CspReportFileTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-csp-" + Guid.NewGuid().ToString("N"));

        public CspReportFileTests() => Directory.CreateDirectory(dir);

        public void Dispose() => Directory.Delete(dir, true);

        private sealed class Hosting : IHostingEnvironmentHelper
        {
            private readonly string settingsFile;

            public Hosting(string dir) => settingsFile = Path.Combine(dir, "appsettings.json");

            public string GetEditableSettingsFilePath() => settingsFile;

            public string GetDefaultSettingsFilePath() => settingsFile;

            public bool IsRunningInContainer() => false;

            public bool SettingsAreEditable => true;
        }

        [Fact]
        public void AppendReadAndClear_WorkNextToTheSettingsFile()
        {
            var file = new CspReportFile(new Hosting(dir));
            file.ReadAll().Should().BeEmpty();

            file.Append("CSP report-only violation: directive=script-src-elem blocked=inline");
            file.Append("CSP report-only violation: directive=img-src blocked=https://x.example");

            File.Exists(Path.Combine(dir, CspReportFile.FileName)).Should().BeTrue();
            string text = file.ReadAll();
            text.Should().Contain("script-src-elem").And.Contain("img-src");
            text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length.Should().Be(2);

            file.Clear();
            file.ReadAll().Should().BeEmpty();
        }

        [Fact]
        public void FullFile_IsRotatedInsteadOfGrowingForever()
        {
            var file = new CspReportFile(new Hosting(dir));
            File.WriteAllText(Path.Combine(dir, CspReportFile.FileName), new string('x', (int)CspReportFile.MaxBytes + 10));

            file.Append("fresh line");

            File.Exists(Path.Combine(dir, CspReportFile.FileName + ".1")).Should().BeTrue();
            new FileInfo(Path.Combine(dir, CspReportFile.FileName)).Length.Should().BeLessThan(1000);
            file.ReadAll().Should().Contain("fresh line");
        }
    }
}
