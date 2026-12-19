using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Huherko.FakeSmtp.MsiActions.Tests
{
    public class PrerequisitesTests
    {
        private sealed class FakeProbe : ISystemProbe
        {
            public (string Path, Version Version)? Pwsh { get; set; } = (@"C:\Program Files\PowerShell\7\pwsh.exe", new Version(7, 4, 6));

            public string ImagePath { get; set; }

            public HashSet<int> Busy { get; } = new();

            public int WindowsBuild { get; set; } = 26100;

            public bool Is64BitOperatingSystem { get; set; } = true;

            public (string Path, Version Version)? FindPowerShell(string overridePath) => Pwsh;

            public string GetServiceImagePath(string serviceName) => ImagePath;

            public bool IsTcpPortListening(int port) => Busy.Contains(port);

            public Dictionary<int, PortOwner> Owners { get; } = new();

            public PortOwner GetTcpPortOwner(int port) => Owners.TryGetValue(port, out var o) ? o : null;

            public Dictionary<string, string[]> Frameworks { get; } = new()
            {
                ["Microsoft.NETCore.App"] = new[] { "11.0.0" },
                ["Microsoft.AspNetCore.App"] = new[] { "11.0.0" },
            };

            public IEnumerable<string> GetInstalledFrameworkVersions(string frameworkName) => Frameworks.TryGetValue(frameworkName, out var v) ? v : new string[0];
        }

        [Fact]
        public void SelfContained_DoesNotRequireDotnet()
        {
            var probe = new FakeProbe();
            probe.Frameworks.Clear();
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(), true, true, false)));
        }

        [Fact]
        public void FrameworkDependent_MissingDotnet11_BlocksWithDownloadLink()
        {
            var probe = new FakeProbe();
            probe.Frameworks["Microsoft.AspNetCore.App"] = new[] { "10.0.14", "11.0.0-rc.2.26473.106" };
            var results = Prerequisites.Check(probe, Config(), true, true, false, requireDotnet: true);
            Assert.False(Prerequisites.AllBlockingOk(results));
            var missing = Assert.Single(results, r => !r.Ok);
            Assert.Equal(InstallerErrors.MissingDotnetRuntime, missing.ErrorCode);
            Assert.Equal(Prerequisites.DotnetDownloadUrl, missing.DownloadUrl);
            Assert.Contains("ASP.NET Core Runtime 11", missing.Name);
        }

        [Fact]
        public void FrameworkDependent_NoDotnetAtAll_BlocksBothFrameworks()
        {
            var probe = new FakeProbe();
            probe.Frameworks.Clear();
            Assert.Equal(2, Prerequisites.Check(probe, Config(), true, true, false, requireDotnet: true).Count(r => !r.Ok && r.ErrorCode == InstallerErrors.MissingDotnetRuntime));
        }

        [Fact]
        public void FrameworkDependent_Dotnet11_Passes()
        {
            var probe = new FakeProbe();
            probe.Frameworks["Microsoft.NETCore.App"] = new[] { "10.0.14", "11.0.2" };
            probe.Frameworks["Microsoft.AspNetCore.App"] = new[] { "11.0.0" };
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(), true, true, false, requireDotnet: true)));
        }

        [Fact]
        public void FindBestRuntime_PicksHighestStable11()
        {
            Assert.Equal("11.0.10", Prerequisites.FindBestRuntime(new[] { "11.0.3", "11.0.10", "12.0.0", "11.1.0-preview.1" }));
            Assert.Null(Prerequisites.FindBestRuntime(new[] { "10.0.14", "11.0.0-rc.2.1" }));
        }

        private static InstallerConfig Config(Dictionary<string, string> props = null) => InstallerConfigTests.Parse(props ?? new(), out _);

        [Fact]
        public void AllPresent_Ok()
        {
            var results = Prerequisites.Check(new FakeProbe(), Config(), isAdmin: true, adminBlocking: true, upgradeOrMaintenance: false);
            Assert.True(Prerequisites.AllBlockingOk(results), Prerequisites.ToText(results));
            Assert.DoesNotContain(".NET", Prerequisites.ToText(results));
        }

        [Fact]
        public void OldOrMissingPowerShell_Blocks()
        {
            var probe = new FakeProbe { Pwsh = (@"C:\pwsh\pwsh.exe", new Version(7, 2, 0)) };
            Assert.Equal(InstallerErrors.MissingPowerShell, Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), r => !r.Ok).ErrorCode);
            probe.Pwsh = null;
            Assert.Equal(InstallerErrors.MissingPowerShell, Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), r => !r.Ok).ErrorCode);
        }

        [Fact]
        public void OldWindows_Blocks()
        {
            var probe = new FakeProbe { WindowsBuild = 14393 };
            Assert.Equal(InstallerErrors.UnsupportedWindows, Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), r => !r.Ok).ErrorCode);
        }

        [Fact]
        public void NotAdmin_BlocksOnlyInExecutePhase()
        {
            var ui = Prerequisites.Check(new FakeProbe(), Config(), isAdmin: false, adminBlocking: false, false);
            Assert.True(Prerequisites.AllBlockingOk(ui));
            Assert.Contains("[UWAGA] Uprawnienia administratora", Prerequisites.ToText(ui));
            var exec = Prerequisites.Check(new FakeProbe(), Config(), isAdmin: false, adminBlocking: true, false);
            Assert.Equal(InstallerErrors.NotElevated, Assert.Single(exec, r => !r.Ok).ErrorCode);
        }

        [Fact]
        public void BusyPort_BlocksFirstInstall_NotUpgrade_AndCanBeSkipped()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(25);
            var r = Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), x => !x.Ok);
            Assert.Equal(InstallerErrors.PortInUse, r.ErrorCode);
            Assert.Contains("SMTP 25", r.Detail);
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(), true, true, upgradeOrMaintenance: true)));
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(new() { ["SKIP_PORT_CHECK"] = "1" }), true, true, false)));
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(new() { ["SMTP_PORT"] = "2525" }), true, true, false)));
        }

        [Fact]
        public void BusyPort_MessageNamesTheProcess_AndHowToFreeIt()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(25);
            probe.Owners[25] = new PortOwner { Pid = 7, Path = @"C:\Windows\System32\inetsrv\inetinfo.exe", ProcessName = "inetinfo" };
            var r = Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), x => !x.Ok);
            Assert.Contains(@"SMTP 25 (C:\Windows\System32\inetsrv\inetinfo.exe, PID 7)", r.Detail);
            Assert.Contains("SKIP_PORT_CHECK=1", r.Detail);
            Assert.Contains("SMTP_PORT", r.Detail);
            Assert.DoesNotContain("Huherko.FakeSmtp.exe", r.Detail);
        }

        [Fact]
        public void BusyPort_HeldByOurOwnExe_SaysSoButStillBlocks()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(25);
            probe.Owners[25] = new PortOwner { Pid = 4242, Path = @"D:\Stara\Huherko.FakeSmtp.exe", ProcessName = "Huherko.FakeSmtp" };
            var results = Prerequisites.Check(probe, Config(), true, true, false);
            Assert.False(Prerequisites.AllBlockingOk(results));
            Assert.Contains("Huherko.FakeSmtp.exe - prawdopodobnie", Prerequisites.ToText(results));
        }

        [Fact]
        public void BusyPort_UnknownOwner_StillListsThePort()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(25);
            var r = Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), x => !x.Ok);
            Assert.Contains("SMTP 25", r.Detail);
        }

        [Fact]
        public void PortWithUnknownOwner_Blocks()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(110);
            probe.Owners[110] = new PortOwner { Pid = 4, Path = null, ProcessName = "System" };
            Assert.False(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(new() { ["ENABLE_POP3"] = "1" }), true, true, false)));
        }

        [Fact]
        public void MissingPowerShell_MessageExplainsWhatWasChecked()
        {
            var r = Assert.Single(Prerequisites.Check(new FakeProbe { Pwsh = null }, Config(), true, true, false), x => !x.Ok);
            Assert.Contains("nie znaleziono", r.Detail);
            Assert.Contains("PowerShell 5.1", r.Detail);
            Assert.Contains("Sprawdź ponownie", r.Detail);
        }

        [Fact]
        public void BusyPort443_WithPfx_BlocksFirstInstall_AndMentionsIis()
        {
            var probe = new FakeProbe();
            probe.Busy.Add(443);
            var config = Config(new() { ["TLS_PFX_FILE"] = @"C:\certs\server.pfx" });
            var r = Assert.Single(Prerequisites.Check(probe, config, true, true, false), x => !x.Ok);
            Assert.Equal(InstallerErrors.PortInUse, r.ErrorCode);
            Assert.Contains("WWW HTTPS 443", r.Detail);
            Assert.Contains("IIS", r.Detail);
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(new() { ["TLS_PFX_FILE"] = @"C:\certs\server.pfx", ["WEB_HTTPS"] = "0" }), true, true, false)));
        }

        [Fact]
        public void ExistingServiceFromOtherDirectory_IsConflict_SameDirectoryIsTakeover()
        {
            var probe = new FakeProbe { ImagePath = "\"D:\\Inne\\HuherkoFakeSMTP\\Huherko.FakeSmtp.exe\" --service \"--baseappdatapath=C:\\ProgramData\\HuherkoFakeSMTP\"" };
            Assert.Equal(InstallerErrors.ServiceConflict, Assert.Single(Prerequisites.Check(probe, Config(), true, true, false), r => !r.Ok).ErrorCode);
            probe.ImagePath = "\"C:\\Program Files\\HuherkoFakeSMTP\\Huherko.FakeSmtp.exe\" --service";
            probe.Busy.Add(25); // port zajmuje sama usługa - nie sprawdzamy
            Assert.True(Prerequisites.AllBlockingOk(Prerequisites.Check(probe, Config(), true, true, false)));
        }

        [Theory]
        [InlineData("7.4.6 SHA: 1a2b3c", "7.4.6")]
        [InlineData("7.5.0-preview.3", "7.5.0")]
        [InlineData("7.6", "7.6.0")]
        [InlineData("", null)]
        public void PowerShellVersionParsing(string productVersion, string expected)
        {
            Assert.Equal(expected, Prerequisites.ParsePowerShellVersion(productVersion)?.ToString(3));
        }

        [Theory]
        [InlineData("\"C:\\Program Files\\X\\a.exe\" --service", "C:\\Program Files\\X\\a.exe")]
        [InlineData("C:\\X\\a.exe --service", "C:\\X\\a.exe")]
        public void ExtractExecutable(string imagePath, string expected)
        {
            Assert.Equal(expected, Prerequisites.ExtractExecutable(imagePath));
        }
    }

    public class ScriptRunnerTests
    {
        private static string FindPwsh()
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            {
                foreach (string name in new[] { "pwsh", "pwsh.exe" })
                {
                    string p = Path.Combine(dir, name);
                    if (File.Exists(p)) return p;
                }
            }

            return null;
        }

        [Fact]
        public void PasswordGoesThroughStdin_ArgumentsAreQuoted_ExitCodeAndErrorAreReturned()
        {
            string pwsh = FindPwsh();
            if (pwsh == null) return; // brak PowerShell 7 w środowisku testów

            string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-msi-" + Guid.NewGuid().ToString("N"), "O'Brien zażółć");
            Directory.CreateDirectory(Path.Combine(dir, "deploy"));
            try
            {
                // Atrapa install-service.ps1: wypisuje parametry i hasło ze stdin, kończy się kodem 11 jak prawdziwy skrypt.
                File.WriteAllText(Path.Combine(dir, "deploy", "install-service.ps1"), """
                    param([string] $SourcePath, [string] $InstallDir, [string[]] $FirewallRemoteAddress, [string] $AdminUser, [switch] $AdminPasswordFromStdin, [int] $SmtpPort)
                    Write-Host "==> Krok testowy"
                    Write-Host ("INSTALLDIR=" + $InstallDir)
                    Write-Host ("FW=" + ($FirewallRemoteAddress -join '|'))
                    Write-Host ("ADMIN=" + $AdminUser + " SMTP=" + $SmtpPort)
                    $pw = [Console]::In.ReadLine()
                    Write-Host ("PWLEN=" + $pw.Length + " PWOK=" + ($pw -ceq 'Hasło-ź$(x)`"''!'))
                    [Console]::Error.WriteLine('BŁĄD (11): test')
                    exit 11
                    """, new System.Text.UTF8Encoding(true));

                var config = InstallerConfigTests.Parse(new()
                {
                    ["INSTALLDIR"] = dir,
                    ["FIREWALL_REMOTE_ADDRESSES"] = "10.0.0.0/8,LocalSubnet",
                    ["SMTP_PORT"] = "2525",
                    ["ADMIN_USER"] = "admin",
                    ["ADMIN_PASSWORD"] = "Hasło-ź$(x)`\"'!",
                }, out var errors);

                var lines = new List<string>();
                var steps = new List<string>();
                var result = ScriptRunner.Run(pwsh, config.BuildInstallCommand().Replace("\\deploy\\install-service.ps1", "/deploy/install-service.ps1"), "Hasło-ź$(x)`\"'!", TimeSpan.FromMinutes(2), lines.Add, steps.Add);

                Assert.Equal(11, result.ExitCode);
                Assert.Equal("BŁĄD (11): test", result.LastError);
                Assert.Equal(InstallerErrors.ScriptAdminNotCreated, InstallerErrors.FromInstallScriptExitCode(result.ExitCode));
                Assert.Contains("INSTALLDIR=" + dir, lines);
                Assert.Contains("FW=10.0.0.0/8|LocalSubnet", lines);
                Assert.Contains("ADMIN= SMTP=2525", lines);
                Assert.Contains("PWLEN=15 PWOK=True", lines);
                Assert.Equal(new[] { "Krok testowy" }, steps);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(dir), true);
            }
        }
    }
}
