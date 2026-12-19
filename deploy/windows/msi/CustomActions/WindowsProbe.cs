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
            // Typowa ścieżka poza PATH: także 7-preview i inne podkatalogi (np. wersja instalowana bez wpisu w PATH).
            try
            {
                string psRoot = Path.Combine(programFiles, "PowerShell");
                if (Directory.Exists(psRoot))
                {
                    foreach (string dir in Directory.GetDirectories(psRoot)) candidates.Add(Path.Combine(dir, "pwsh.exe"));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                log($"pwsh: {ex.Message}");
            }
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

        public PortOwner GetTcpPortOwner(int port)
        {
            try
            {
                int pid = NativePorts.FindListenerPid(port);
                if (pid <= 0) return null;
                string path = NativePorts.GetProcessPath(pid);
                string name = null;
                try { using (var p = Process.GetProcessById(pid)) name = p.ProcessName; }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { }
                log($"port {port}: PID {pid}, {path ?? name}");
                return new PortOwner { Pid = pid, Path = path, ProcessName = name };
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                log($"port {port}: nie ustalono właściciela: {ex.Message}");
                return null;
            }
        }

        /// <summary>Wersje frameworka z katalogów shared\<framework> w katalogach .NET x64 (tam szuka ich host także dla usługi).</summary>
        public IEnumerable<string> GetInstalledFrameworkVersions(string frameworkName)
        {
            var roots = new List<string>();
            using (var key = OpenLocalMachine64(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
            {
                if (key?.GetValue("InstallLocation") is string loc && loc.Length > 0) roots.Add(loc);
            }

            string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            roots.Add(Path.Combine(programFiles, "dotnet"));

            var versions = new List<string>();
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string dir = Path.Combine(root, "shared", frameworkName);
                    if (!Directory.Exists(dir)) continue;
                    foreach (string sub in Directory.GetDirectories(dir)) versions.Add(Path.GetFileName(sub));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    log($"{frameworkName}: {root}: {ex.Message}");
                }
            }

            log($"{frameworkName}: {string.Join(", ", versions)}");
            return versions;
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
