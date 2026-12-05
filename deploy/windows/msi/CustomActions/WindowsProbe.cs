using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>Stan prawdziwego Windows: rejestr (widok 64-bitowy), katalogi .NET, pwsh.exe, porty TCP.</summary>
    public sealed class WindowsProbe : ISystemProbe
    {
        private readonly Action<string> log;

        public WindowsProbe(Action<string> log)
        {
            this.log = log ?? (_ => { });
        }

        public IEnumerable<string> GetSharedFrameworkVersions(string frameworkName)
        {
            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Katalogi wspólnych frameworków: tam host .NET naprawdę szuka runtime'u (także dla usługi).
            foreach (string root in GetDotnetRoots())
            {
                string dir = Path.Combine(root, "shared", frameworkName);
                if (!Directory.Exists(dir)) continue;
                foreach (string d in Directory.GetDirectories(dir))
                {
                    if (File.Exists(Path.Combine(d, frameworkName + ".deps.json"))) versions.Add(Path.GetFileName(d));
                }
            }

            // 2. Wpisy instalatorów .NET (HKLM\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\<framework>).
            using (var key = OpenLocalMachine64($@"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\{frameworkName}"))
            {
                if (key != null)
                {
                    foreach (string name in key.GetValueNames()) versions.Add(name);
                }
            }

            log($"{frameworkName}: {(versions.Count == 0 ? "brak" : string.Join(", ", versions.OrderBy(v => v)))}");
            return versions;
        }

        public (string Path, Version Version)? FindPowerShell(string overridePath)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(overridePath)) candidates.Add(overridePath.Trim());

            using (var key = OpenLocalMachine64(@"SOFTWARE\Microsoft\PowerShellCore\InstalledVersions"))
            {
                if (key != null)
                {
                    foreach (string sub in key.GetSubKeyNames())
                    {
                        using (var k = key.OpenSubKey(sub))
                        {
                            if (k?.GetValue("InstallLocation") is string loc) candidates.Add(Path.Combine(loc, "pwsh.exe"));
                        }
                    }
                }
            }

            string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            candidates.Add(Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"));
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
            {
                if (dir.Trim().Length > 0) candidates.Add(Path.Combine(dir.Trim(), "pwsh.exe"));
            }

            (string, Version)? best = null;
            foreach (string c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(c)) continue;
                    var version = Prerequisites.ParsePowerShellVersion(FileVersionInfo.GetVersionInfo(c).ProductVersion);
                    log($"pwsh: {c} = {version}");
                    if (version == null) continue;
                    if (!string.IsNullOrWhiteSpace(overridePath) && c.Equals(overridePath.Trim(), StringComparison.OrdinalIgnoreCase)) return (c, version);
                    if (best == null || version > best.Value.Item2) best = (c, version);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    log($"pwsh: {c}: {ex.Message}");
                }
            }

            return best;
        }

        public int WindowsBuild
        {
            get
            {
                using (var key = OpenLocalMachine64(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    return int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out int build) ? build : Environment.OSVersion.Version.Build;
                }
            }
        }

        public bool Is64BitOperatingSystem => Environment.Is64BitOperatingSystem;

        public string GetServiceImagePath(string serviceName)
        {
            using (var key = OpenLocalMachine64(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
            {
                return key?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            }
        }

        public bool IsTcpPortListening(int port) =>
            IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

        private static IEnumerable<string> GetDotnetRoots()
        {
            var roots = new List<string>();
            using (var key = OpenLocalMachine64(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
            {
                if (key?.GetValue("InstallLocation") is string loc && loc.Length > 0) roots.Add(loc);
            }

            string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            roots.Add(Path.Combine(programFiles, "dotnet"));
            return roots.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static RegistryKey OpenLocalMachine64(string path)
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                return hklm.OpenSubKey(path);
            }
        }
    }
}
