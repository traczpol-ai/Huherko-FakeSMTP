using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Huherko.FakeSmtp.MsiActions.Tests
{
    public class InstallerConfigTests
    {
        private const string Password = "Mocne-Haslo-2026!";

        internal static InstallerConfig Parse(Dictionary<string, string> props, out List<InstallerError> errors)
        {
            var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["INSTALLDIR"] = @"C:\Program Files\HuherkoFakeSMTP\" };
            foreach (var kv in props) all[kv.Key] = kv.Value;
            errors = new List<InstallerError>();
            return InstallerConfig.Parse(n => all.TryGetValue(n, out var v) ? v : null, errors);
        }

        [Fact]
        public void Defaults_NoProperties_KeepEverythingAndGenerateAdminPassword()
        {
            var c = Parse(new(), out var errors);
            Assert.Empty(errors);
            string cmd = c.BuildInstallCommand();
            Assert.StartsWith(InstallerConfig.EncodingPrologue, cmd);
            Assert.Contains(@"& 'C:\Program Files\HuherkoFakeSMTP\deploy\install-service.ps1' -SourcePath 'C:\Program Files\HuherkoFakeSMTP\' -InstallDir 'C:\Program Files\HuherkoFakeSMTP\'", cmd);
            Assert.Contains("-GenerateAdminPassword", cmd);
            foreach (string p in new[] { "-SmtpPort", "-EnableImap", "-DisableImap", "-ImapPort", "-FirewallRemoteAddress", "-DataDir", "-ServiceAccount", "-NoStart" })
            {
                Assert.DoesNotContain(p, cmd);
            }

            Assert.EndsWith("; exit $LASTEXITCODE", cmd);
        }

        [Fact]
        public void AllProperties_MapToScriptParameters()
        {
            var c = Parse(new()
            {
                ["DATADIR"] = @"D:\Dane\FakeSmtp",
                ["SERVICE_ACCOUNT"] = "LocalService",
                ["SMTP_PORT"] = "2525",
                ["ENABLE_IMAP"] = "1",
                ["IMAP_PORT"] = "1143",
                ["ENABLE_POP3"] = "1",
                ["LISTEN_ADDRESS"] = "10.1.2.3",
                ["WEB_URLS"] = "https://*:5443;http://127.0.0.1:5000",
                ["FIREWALL_REMOTE_ADDRESSES"] = "10.0.0.0/8, LocalSubnet;192.168.1.10-192.168.1.20",
                ["FIREWALL_PROFILES"] = "domain,Private",
                ["ADMIN_USER"] = "admin",
                ["ADMIN_PASSWORD"] = Password,
                ["START_SERVICE"] = "0",
            }, out var errors);
            Assert.Empty(errors);
            string cmd = c.BuildInstallCommand();
            Assert.Contains(@"-DataDir 'D:\Dane\FakeSmtp'", cmd);
            Assert.Contains("-ServiceAccount 'LocalService'", cmd);
            Assert.Contains("-SmtpPort 2525", cmd);
            Assert.Contains("-ImapPort 1143", cmd);
            Assert.Contains("-EnablePop3", cmd);
            Assert.Contains("-BindAddress '10.1.2.3'", cmd);
            Assert.Contains("-WebUrls 'https://*:5443;http://127.0.0.1:5000'", cmd);
            Assert.Contains("-FirewallRemoteAddress '10.0.0.0/8','LocalSubnet','192.168.1.10-192.168.1.20'", cmd);
            Assert.Contains("-FirewallProfile 'Domain','Private'", cmd);
            Assert.Contains("-AdminPasswordFromStdin", cmd);
            Assert.DoesNotContain("-AdminUser", cmd);
            Assert.Contains("-NoStart", cmd);
            Assert.DoesNotContain(Password, cmd);
            Assert.DoesNotContain(Password, c.Describe(true));
            Assert.DoesNotContain(Password, InstallerConfig.BuildPwshArguments(cmd));
        }

        [Fact]
        public void ImapPop3_DisableWins_PortAloneEnables()
        {
            var c = Parse(new() { ["ENABLE_IMAP"] = "0", ["IMAP_PORT"] = "143", ["POP3_PORT"] = "1110" }, out var errors);
            Assert.Empty(errors);
            string cmd = c.BuildInstallCommand();
            Assert.Contains("-DisableImap", cmd);
            Assert.DoesNotContain("-ImapPort", cmd);
            Assert.Contains("-Pop3Port 1110", cmd);
        }

        [Theory] // S11-021
        [InlineData(@"C:\", true)]
        [InlineData("d:", true)]
        [InlineData(@"C:/", true)]
        [InlineData(@"\\server\share", true)]
        [InlineData(@"C:\Users", true)]
        [InlineData(@"C:\Program Files (x86)\", true)]
        [InlineData(@"c:\windows\system32\fakesmtp", true)]
        [InlineData(@"C:\Data\..", true)]
        [InlineData(@"C:\ProgramData\HuherkoFakeSMTP\..\", true)]
        [InlineData(@"C:\ProgramData.", true)]
        [InlineData("", true)]
        [InlineData(@"C:\ProgramData\HuherkoFakeSMTP", false)]
        [InlineData(@"D:\FakeSmtp", false)]
        [InlineData(@"\\server\share\fakesmtp", false)]
        [InlineData(@"C:\WindowsData", false)]
        public void SystemDirectories_AreNeverADataDirectory(string path, bool isProtected)
        {
            Assert.Equal(isProtected, InstallerConfig.IsProtectedDirectory(path));
        }

        [Theory]
        [InlineData("INSTALLDIR", @"C:\")]
        [InlineData("INSTALLDIR", @"C:\Program Files")]
        [InlineData("SMTP_PORT", "0")]
        [InlineData("SMTP_PORT", "65536")]
        [InlineData("SMTP_PORT", "25a")]
        [InlineData("IMAP_PORT", "-1")]
        [InlineData("ENABLE_IMAP", "maybe")]
        [InlineData("LISTEN_ADDRESS", "serwer.local")]
        [InlineData("WEB_URLS", "ftp://x:21")]
        [InlineData("WEB_URLS", "http://*:99999")]
        [InlineData("FIREWALL_REMOTE_ADDRESSES", "Any")]
        [InlineData("FIREWALL_REMOTE_ADDRESSES", "0.0.0.0/0")]
        [InlineData("FIREWALL_REMOTE_ADDRESSES", "10.0.0.0/8;rm -rf")]
        [InlineData("FIREWALL_PROFILES", "Work")]
        [InlineData("SERVICE_ACCOUNT", "LocalSystem")]
        [InlineData("SERVICE_ACCOUNT", @"FIRMA\jan")]
        [InlineData("DATADIR", "dane")]
        [InlineData("DATADIR", @"D:\")]
        [InlineData("DATADIR", @"C:\Windows\Temp\x")]
        [InlineData("DATADIR", @"C:\ProgramData\")]
        [InlineData("DATADIR", @"C:\Program Files\HuherkoFakeSMTP\data")]
        [InlineData("START_SERVICE", "2")]
        public void InvalidValues_AreRejected(string property, string value)
        {
            Parse(new() { [property] = value }, out var errors);
            var error = Assert.Single(errors);
            Assert.Equal(InstallerErrors.InvalidProperty, error.Code);
            Assert.StartsWith("FAKESMTP-25010:", error.ToString());
        }

        [Theory]
        [InlineData("Virtual")]
        [InlineData("NetworkService")]
        [InlineData(@"NT AUTHORITY\LocalService")]
        [InlineData(@"NT SERVICE\HuherkoFakeSMTP")]
        [InlineData(@"FIRMA\svc-fakesmtp$")]
        public void SupportedServiceAccounts(string account)
        {
            Parse(new() { ["SERVICE_ACCOUNT"] = account }, out var errors);
            Assert.Empty(errors);
        }

        [Fact]
        public void AdminLogin_IsFixed_AdminUserPropertyIsIgnored()
        {
            var c = Parse(new() { ["ADMIN_USER"] = "ktos-inny", ["ADMIN_PASSWORD"] = Password }, out var errors);
            Assert.Empty(errors);
            Assert.Equal("admin", c.AdminUser);
            Assert.Equal("ktos-inny", c.IgnoredAdminUser);
            string cmd = c.BuildInstallCommand();
            Assert.DoesNotContain("ktos-inny", cmd);
            Assert.DoesNotContain("-AdminUser", cmd);
            Assert.Contains("-AdminPasswordFromStdin", cmd);
            Assert.Contains("ignored", c.Describe(true));
        }

        [Fact]
        public void AdminUserWithoutPassword_GeneratesPassword_AndIsNotAnError()
        {
            var c = Parse(new() { ["ADMIN_USER"] = "admin" }, out var errors);
            Assert.Empty(errors);
            Assert.Equal(string.Empty, c.AdminUser);
            Assert.Contains("-GenerateAdminPassword", c.BuildInstallCommand());
        }

        [Fact]
        public void PasswordAlone_CreatesAdminNamedAdmin()
        {
            var c = Parse(new() { ["ADMIN_PASSWORD"] = Password }, out var errors);
            Assert.Empty(errors);
            Assert.Equal("admin", c.AdminUser);
        }

        [Theory]
        [InlineData("admin", "krotkie")]
        [InlineData("admin", "admin-ma-dlugie-haslo")]
        [InlineData("admin", "password1234")]
        public void AdminPolicy_SameRulesAsApplication(string user, string password)
        {
            Parse(new() { ["ADMIN_USER"] = user, ["ADMIN_PASSWORD"] = password }, out var errors);
            Assert.NotEmpty(errors);
            Assert.All(errors, e => Assert.Equal(InstallerErrors.InvalidAdminAccount, e.Code));
            Assert.All(errors, e => Assert.DoesNotContain(password, e.ToString()));
        }

        [Fact]
        public void SkipFirewallAndAddresses_AreContradictory()
        {
            Parse(new() { ["SKIP_FIREWALL"] = "1", ["FIREWALL_REMOTE_ADDRESSES"] = "10.0.0.0/8" }, out var errors);
            Assert.Single(errors);
        }

        [Fact]
        public void Quote_DoublesApostrophes_IncludingTypographic()
        {
            Assert.Equal("'C:\\O''Brien'", InstallerConfig.Quote("C:\\O'Brien"));
            Assert.Equal("'a\u2019\u2019b'", InstallerConfig.Quote("a\u2019b"));
            Assert.Equal("'$(calc)'", InstallerConfig.Quote("$(calc)"));
        }

        [Fact]
        public void PwshArguments_UseEncodedCommand()
        {
            string args = InstallerConfig.BuildPwshArguments("Write-Host 'zażółć'");
            Assert.StartsWith("-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand ", args);
            string encoded = args.Split(' ').Last();
            Assert.Equal("Write-Host 'zażółć'", Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
        }

        [Fact]
        public void UninstallCommand_RemovesDataUnlessKeepRequested()
        {
            string remove = InstallerConfig.BuildUninstallCommand(@"C:\Program Files\HuherkoFakeSMTP", true);
            Assert.Contains(@"& 'C:\Program Files\HuherkoFakeSMTP\deploy\uninstall-service.ps1' -InstallDir 'C:\Program Files\HuherkoFakeSMTP' -KeepProgramFiles -Confirm:$false", remove);
            Assert.DoesNotContain("-KeepData", remove);
            Assert.DoesNotContain("-RemoveData", remove);
            Assert.Contains(" -KeepData", InstallerConfig.BuildUninstallCommand(@"C:\x", false));
        }

        [Fact]
        public void FallbackCleanup_RemovesImportedCertificateOnlyWithData()
        {
            Assert.Contains("Cert:\\LocalMachine\\My", InstallerConfig.BuildFallbackCleanupArguments(true));
            // Certificates imported by the Polish installer (up to 1.0.26) carry the old marker.
            Assert.Contains("'Huherko FakeSMTP (imported by the installer)'", InstallerConfig.BuildFallbackCleanupArguments(true));
            Assert.Contains("'Huherko FakeSMTP (zaimportowany przez instalator)'", InstallerConfig.BuildFallbackCleanupArguments(true));
            Assert.DoesNotContain("LocalMachine", InstallerConfig.BuildFallbackCleanupArguments(false));
            Assert.Contains("Remove-NetFirewallRule", InstallerConfig.BuildFallbackCleanupArguments(false));
        }

        [Fact]
        public void ListeningPorts_FirstInstallDefaults()
        {
            var c = Parse(new() { ["ENABLE_POP3"] = "1" }, out _);
            Assert.Equal(new[] { ("SMTP", 25), ("POP3", 110), ("WWW", 5000) }, c.GetListeningPorts(true).ToArray());
            var u = Parse(new(), out _);
            Assert.Empty(u.GetListeningPorts(false));
        }

        [Fact]
        public void WebHttps_NotSet_AddsNoWebHttpsParameters()
        {
            string cmd = Parse(new(), out var errors).BuildInstallCommand();
            Assert.Empty(errors);
            Assert.DoesNotContain("WebHttps", cmd);
            Assert.DoesNotContain("DisableWebHttps", cmd);
        }

        [Fact]
        public void WebHttps_Properties_MapToScriptParameters()
        {
            string on = Parse(new() { ["WEB_HTTPS"] = "1", ["WEB_HTTPS_REDIRECT"] = "1" }, out var e1).BuildInstallCommand();
            Assert.Empty(e1);
            Assert.Contains(" -WebHttps -WebHttpsRedirect", on);

            string redirectOff = Parse(new() { ["WEB_HTTPS"] = "1", ["WEB_HTTPS_REDIRECT"] = "0" }, out _).BuildInstallCommand();
            Assert.Contains(" -WebHttps -DisableWebHttpsRedirect", redirectOff);

            string off = Parse(new() { ["WEB_HTTPS"] = "0" }, out var e2).BuildInstallCommand();
            Assert.Empty(e2);
            Assert.Contains(" -DisableWebHttps", off);
            Assert.DoesNotContain("-WebHttps ", off);
        }

        [Fact]
        public void WebHttps_RedirectWithHttpsOff_IsRejected()
        {
            Parse(new() { ["WEB_HTTPS"] = "0", ["WEB_HTTPS_REDIRECT"] = "1" }, out var errors);
            Assert.Contains(errors, e => e.Detail.Contains("WEB_HTTPS_REDIRECT"));
        }

        [Fact]
        public void WebHttps_FirstInstallWithPfx_ReservesHttpsPort()
        {
            var c = Parse(new() { ["TLS_PFX_FILE"] = @"C:\certs\server.pfx" }, out _);
            Assert.Contains(("WWW HTTPS", 443), c.GetListeningPorts(firstInstall: true));
            Assert.DoesNotContain(("WWW HTTPS", 443), c.GetListeningPorts(firstInstall: false));
        }
    }
}
