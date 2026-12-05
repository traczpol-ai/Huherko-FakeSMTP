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
        /// <summary>Wersje wspólnego frameworka .NET x64 (np. "Microsoft.AspNetCore.App"), np. "11.0.0".</summary>
        IEnumerable<string> GetSharedFrameworkVersions(string frameworkName);

        /// <summary>Ścieżka pwsh.exe i jego wersja albo null.</summary>
        (string Path, Version Version)? FindPowerShell(string overridePath);

        int WindowsBuild { get; }

        bool Is64BitOperatingSystem { get; }

        /// <summary>ImagePath usługi z rejestru albo null, gdy usługi nie ma.</summary>
        string GetServiceImagePath(string serviceName);

        bool IsTcpPortListening(int port);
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

        public string ToLine() => (Ok ? "[OK]   " : Blocking ? "[BRAK] " : "[UWAGA] ") + Name + (string.IsNullOrEmpty(Detail) ? string.Empty : ": " + Detail);
    }

    /// <summary>
    /// Sprawdzenie wymaganych komponentów. Instalator niczego nie doinstalowuje (decyzja właściciela 2026-12-05):
    /// brak komponentu blokuje kreator (Dalej wyłączone, "Sprawdź ponownie") i kończy cichą instalację błędem FAKESMTP-250xx.
    /// </summary>
    public static class Prerequisites
    {
        public const string ServiceName = "HuherkoFakeSMTP";
        public const int RequiredDotnetMajor = 11;
        public static readonly Version MinimumPowerShell = new Version(7, 4);
        public const int MinimumWindowsBuild = 17763; // Windows 10 1809 / Windows Server 2019
        public const string DotnetDownloadUrl = "https://dotnet.microsoft.com/download/dotnet/11.0";
        public const string PowerShellDownloadUrl = "https://aka.ms/powershell-release?tag=lts";

        public static List<PrerequisiteResult> Check(ISystemProbe probe, InstallerConfig config, bool isAdmin, bool adminBlocking,
            bool upgradeOrMaintenance)
        {
            var results = new List<PrerequisiteResult>();

            int build = probe.WindowsBuild;
            results.Add(new PrerequisiteResult
            {
                Name = "Windows 10 1809 / Windows Server 2019 lub nowszy, 64-bitowy",
                Ok = build >= MinimumWindowsBuild && probe.Is64BitOperatingSystem,
                Detail = $"kompilacja {build}{(probe.Is64BitOperatingSystem ? string.Empty : ", system 32-bitowy")}",
                ErrorCode = InstallerErrors.UnsupportedWindows,
            });

            results.Add(new PrerequisiteResult
            {
                Name = "Uprawnienia administratora",
                Ok = isAdmin,
                Blocking = adminBlocking,
                Detail = isAdmin ? "są" : adminBlocking ? "uruchom instalację jako administrator" : "przy instalacji Windows poprosi o zgodę administratora (UAC)",
                ErrorCode = InstallerErrors.NotElevated,
            });

            foreach (var (fx, label) in new[] { ("Microsoft.NETCore.App", ".NET Runtime 11 (x64)"), ("Microsoft.AspNetCore.App", "ASP.NET Core Runtime 11 (x64)") })
            {
                string best = BestRuntime(probe.GetSharedFrameworkVersions(fx));
                results.Add(new PrerequisiteResult
                {
                    Name = label,
                    Ok = best != null,
                    Detail = best != null ? "wersja " + best : "nie znaleziono; zainstaluj \"ASP.NET Core Runtime 11 - Windows Hosting Bundle\" albo \"ASP.NET Core Runtime 11 (x64)\" i \".NET Runtime 11 (x64)\" ze strony " + DotnetDownloadUrl,
                    ErrorCode = InstallerErrors.MissingDotnetRuntime,
                    DownloadUrl = DotnetDownloadUrl,
                });
            }

            var pwsh = probe.FindPowerShell(config?.PwshPath);
            bool pwshOk = pwsh.HasValue && pwsh.Value.Version >= MinimumPowerShell;
            results.Add(new PrerequisiteResult
            {
                Name = $"PowerShell {MinimumPowerShell.Major}.{MinimumPowerShell.Minor} lub nowszy (pwsh.exe)",
                Ok = pwshOk,
                Detail = pwsh.HasValue
                    ? $"wersja {pwsh.Value.Version} w {pwsh.Value.Path}{(pwshOk ? string.Empty : " - za stara")}"
                    : "nie znaleziono; zainstaluj PowerShell 7 LTS (MSI x64) ze strony " + PowerShellDownloadUrl,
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
                    Name = "Brak konfliktu z istniejącą usługą " + ServiceName,
                    Ok = sameDir,
                    Detail = sameDir
                        ? "usługa istnieje w tym katalogu i zostanie zaktualizowana (dane zostają)"
                        : $"usługa istnieje, ale uruchamia {exe ?? imagePath}; odinstaluj ją (deploy\\uninstall-service.ps1, bez -RemoveData) albo instaluj do tego samego katalogu (INSTALLDIR)",
                    ErrorCode = InstallerErrors.ServiceConflict,
                });
            }

            // Porty sprawdzamy tylko, gdy nie ma jeszcze usługi: przy aktualizacji zajmuje je sama usługa.
            if (config != null && imagePath == null && !upgradeOrMaintenance && !config.SkipPortCheck)
            {
                var busy = config.GetListeningPorts(firstInstall: true).Where(p => probe.IsTcpPortListening(p.Port)).ToList();
                results.Add(new PrerequisiteResult
                {
                    Name = "Wolne porty (" + string.Join(", ", config.GetListeningPorts(true).Select(p => $"{p.Name} {p.Port}")) + ")",
                    Ok = busy.Count == 0,
                    Detail = busy.Count == 0 ? "wolne" : "zajęte: " + string.Join(", ", busy.Select(p => $"{p.Name} {p.Port}")) +
                        " - zatrzymaj program, który ich używa, albo wybierz inne porty (SKIP_PORT_CHECK=1 pomija sprawdzenie)",
                    ErrorCode = InstallerErrors.PortInUse,
                });
            }

            return results;
        }

        public static bool AllBlockingOk(IEnumerable<PrerequisiteResult> results) => results.All(r => r.Ok || !r.Blocking);

        public static string ToText(IEnumerable<PrerequisiteResult> results)
        {
            var sb = new StringBuilder();
            foreach (var r in results) sb.AppendLine(r.ToLine());
            return sb.ToString().TrimEnd();
        }

        /// <summary>Najwyższa wersja 11.x bez sufiksu (wersja preview nie spełnia wymagania 11.0.0) albo null.</summary>
        public static string BestRuntime(IEnumerable<string> versions)
        {
            return (versions ?? Enumerable.Empty<string>())
                .Where(v => Regex.IsMatch(v ?? string.Empty, @"^\d+\.\d+\.\d+$"))
                .Select(v => new Version(v))
                .Where(v => v.Major == RequiredDotnetMajor)
                .OrderByDescending(v => v)
                .Select(v => v.ToString(3))
                .FirstOrDefault();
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
