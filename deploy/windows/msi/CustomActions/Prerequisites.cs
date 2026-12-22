using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>Dostęp do stanu systemu (Windows w akcjach MSI, atrapa w testach).</summary>
    public interface ISystemProbe
    {
        /// <summary>Ścieżka pwsh.exe i jego wersja albo null.</summary>
        (string Path, Version Version)? FindPowerShell(string overridePath);

        int WindowsBuild { get; }

        bool Is64BitOperatingSystem { get; }

        /// <summary>ImagePath usługi z rejestru albo null, gdy usługi nie ma.</summary>
        string GetServiceImagePath(string serviceName);

        bool IsTcpPortListening(int port);

        /// <summary>Program nasłuchujący na porcie TCP (PID, ścieżka pliku exe, nazwa procesu) albo null, gdy nie da się ustalić.</summary>
        PortOwner GetTcpPortOwner(int port);
    }

    public sealed class PortOwner
    {
        public int Pid { get; set; }

        /// <summary>Pełna ścieżka pliku exe (może być pusta, gdy brak uprawnień do procesu).</summary>
        public string Path { get; set; }

        public string ProcessName { get; set; }
    }

    public sealed class PrerequisiteResult
    {
        public string Name { get; set; }

        public bool Ok { get; set; }

        /// <summary>Brak blokuje instalację (w kreatorze przycisk Dalej, w trybie cichym błąd).</summary>
        public bool Blocking { get; set; } = true;

        public string Detail { get; set; }

        public int ErrorCode { get; set; }

        public string DownloadUrl { get; set; }

        public string ToLine() => (Ok ? "[OK] " : Blocking ? "[MISSING] " : "[NOTE] ") + Name + (string.IsNullOrEmpty(Detail) ? string.Empty : ": " + Detail);
    }

    /// <summary>
    /// Sprawdzenie wymaganych komponentów. Program jest self-contained (ma własne środowisko .NET 11, ADR-066), więc .NET nie jest wymagany. Instalator niczego nie doinstalowuje (decyzja właściciela 2026-12-05):
    /// brak komponentu blokuje kreator (Dalej wyłączone, "Check again") i kończy cichą instalację błędem FAKESMTP-250xx.
    /// </summary>
    public static class Prerequisites
    {
        public const string ServiceName = "HuherkoFakeSMTP";
        /// <summary>Plik programu usługi: proces o tej nazwie na porcie to nasza własna (starsza) instalacja.</summary>
        public const string ServiceExeName = "Huherko.FakeSmtp.exe";
        public static readonly Version MinimumPowerShell = new Version(7, 4);
        public const int MinimumWindowsBuild = 17763; // Windows 10 1809 / Windows Server 2019
        public const string PowerShellDownloadUrl = "https://aka.ms/powershell-release?tag=lts";

        public static List<PrerequisiteResult> Check(ISystemProbe probe, InstallerConfig config, bool isAdmin, bool adminBlocking,
            bool upgradeOrMaintenance)
        {
            var results = new List<PrerequisiteResult>();

            int build = probe.WindowsBuild;
            results.Add(new PrerequisiteResult
            {
                Name = "Windows 10 1809 / Windows Server 2019 or later, 64-bit",
                Ok = build >= MinimumWindowsBuild && probe.Is64BitOperatingSystem,
                Detail = $"build {build}{(probe.Is64BitOperatingSystem ? string.Empty : ", 32-bit system")}",
                ErrorCode = InstallerErrors.UnsupportedWindows,
            });

            results.Add(new PrerequisiteResult
            {
                Name = "Administrator rights",
                Ok = isAdmin,
                Blocking = adminBlocking,
                Detail = isAdmin ? "yes" : adminBlocking ? "run the installation as administrator" : "Windows asks for the administrator's consent during the installation (UAC)",
                ErrorCode = InstallerErrors.NotElevated,
            });

            var pwsh = probe.FindPowerShell(config?.PwshPath);
            bool pwshOk = pwsh.HasValue && pwsh.Value.Version >= MinimumPowerShell;
            results.Add(new PrerequisiteResult
            {
                Name = $"PowerShell {MinimumPowerShell.Major}.{MinimumPowerShell.Minor} or later (pwsh.exe)",
                Ok = pwshOk,
                Detail = pwsh.HasValue
                    ? $"version {pwsh.Value.Version} in {pwsh.Value.Path}{(pwshOk ? string.Empty : " - too old")}"
                    : "not found on this computer (checked the registry, C:\\Program Files\\PowerShell\\* and PATH; Windows PowerShell 5.1 is not enough). Install PowerShell 7 LTS (MSI x64) from " + PowerShellDownloadUrl + " and click Check again",
                ErrorCode = InstallerErrors.MissingPowerShell,
                DownloadUrl = PowerShellDownloadUrl,
            });

            string imagePath = probe.GetServiceImagePath(ServiceName);
            if (imagePath != null && config != null && !string.IsNullOrEmpty(config.InstallDir))
            {
                string exe = ExtractExecutable(imagePath);
                bool sameDir = exe != null && exe.StartsWith(config.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                results.Add(new PrerequisiteResult
                {
                    Name = "No conflict with an existing service " + ServiceName,
                    Ok = sameDir,
                    Detail = sameDir
                        ? "the service exists in this directory and will be updated (the data is kept)"
                        : $"the service exists but runs {exe ?? imagePath}; uninstall it (deploy\\uninstall-service.ps1, with -KeepData to keep the data) or install to the same directory (INSTALLDIR)",
                    ErrorCode = InstallerErrors.ServiceConflict,
                });
            }

            // Porty sprawdzamy tylko, gdy nie ma jeszcze usługi: przy aktualizacji zajmuje je sama usługa.
            // Komunikat podaje, KTÓRY program zajmuje port (PID i ścieżka), o ile da się to odczytać.
            if (config != null && imagePath == null && !upgradeOrMaintenance && !config.SkipPortCheck)
            {
                var ports = config.GetListeningPorts(firstInstall: true);
                var busy = ports.Where(p => probe.IsTcpPortListening(p.Port))
                    .Select(p => { var o = probe.GetTcpPortOwner(p.Port); return new { p.Name, p.Port, Text = o == null ? $"{p.Name} {p.Port}" : $"{p.Name} {p.Port} ({Describe(o)})", Own = IsOwnProcess(o, config.InstallDir) }; })
                    .ToList();
                results.Add(new PrerequisiteResult
                {
                    Name = "Free ports (" + string.Join(", ", ports.Select(p => $"{p.Name} {p.Port}")) + ")",
                    Ok = busy.Count == 0,
                    Detail = busy.Count == 0 ? "free" : "used by: " + string.Join("; ", busy.Select(p => p.Text)) +
                        ". Stop this program or service (services: services.msc; port 25 is often used by IIS SMTP or Exchange), choose other ports in the wizard (SMTP_PORT, IMAP_PORT, POP3_PORT, WEB_URLS) or use SKIP_PORT_CHECK=1 to skip this check" +
                        (busy.Any(p => p.Own) ? ". Note: the port is used by " + ServiceExeName + " - this application is probably already installed or was started by hand" : string.Empty) +
                        (busy.Any(p => p.Port == 443) ? ". Port 443 (HTTPS of the web panel) is usually used by IIS or another web server: stop it, set WEB_HTTPS=0 or give WEB_URLS with another https port" : string.Empty),
                    ErrorCode = InstallerErrors.PortInUse,
                });
            }

            return results;
        }

        /// <summary>Czy proces na porcie to nasz program (tylko do podpowiedzi w komunikacie, nie zmienia wyniku sprawdzenia).</summary>
        public static bool IsOwnProcess(PortOwner owner, string installDir)
        {
            if (owner == null || string.IsNullOrWhiteSpace(owner.Path)) return false;
            if (string.Equals(System.IO.Path.GetFileName(owner.Path), ServiceExeName, StringComparison.OrdinalIgnoreCase)) return true;
            return !string.IsNullOrEmpty(installDir) && owner.Path.StartsWith(installDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string Describe(PortOwner o) =>
            string.IsNullOrEmpty(o.Path) ? $"{o.ProcessName ?? "process"}, PID {o.Pid}" : $"{o.Path}, PID {o.Pid}";

        public static bool AllBlockingOk(IEnumerable<PrerequisiteResult> results) => results.All(r => r.Ok || !r.Blocking);

        public static string ToText(IEnumerable<PrerequisiteResult> results)
        {
            var sb = new StringBuilder();
            foreach (var r in results) sb.AppendLine(r.ToLine());
            return sb.ToString().TrimEnd();
        }

        /// <summary>Wersja z ProductVersion pwsh.exe, np. "7.4.6 SHA: abc" albo "7.5.0-preview.3".</summary>
        public static Version ParsePowerShellVersion(string productVersion)
        {
            var m = Regex.Match(productVersion ?? string.Empty, @"^(\d+)\.(\d+)(\.(\d+))?");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0);
        }

        /// <summary>Ścieżka programu z ImagePath usługi ("C:\a b\x.exe" --service ... albo C:\x.exe --service).</summary>
        public static string ExtractExecutable(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return null;
            string p = imagePath.Trim();
            if (p.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = p.IndexOf('"', 1);
                return end > 1 ? p.Substring(1, end - 1) : null;
            }

            int exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? p.Substring(0, exe + 4) : p.Split(' ')[0];
        }
    }
}
