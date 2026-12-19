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

        /// <summary>Wersje wspólnego frameworka .NET x64 (np. "Microsoft.AspNetCore.App"), np. "11.0.1" albo "11.0.0-rc.2.1".</summary>
        IEnumerable<string> GetInstalledFrameworkVersions(string frameworkName);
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

        public string ToLine() => (Ok ? "[OK]   " : Blocking ? "[BRAK] " : "[UWAGA] ") + Name + (string.IsNullOrEmpty(Detail) ? string.Empty : ": " + Detail);
    }

    /// <summary>
    /// Sprawdzenie wymaganych komponentów. Wariant self-contained (ADR-066) nie wymaga .NET; wariant zależny od frameworka (requireDotnet, ADR-090) wymaga ASP.NET Core Runtime 11. Instalator niczego nie doinstalowuje (decyzja właściciela 2026-12-05):
    /// brak komponentu blokuje kreator (Dalej wyłączone, "Sprawdź ponownie") i kończy cichą instalację błędem FAKESMTP-250xx.
    /// </summary>
    public static class Prerequisites
    {
        public const string ServiceName = "HuherkoFakeSMTP";
        /// <summary>Plik programu usługi: proces o tej nazwie na porcie to nasza własna (starsza) instalacja.</summary>
        public const string ServiceExeName = "Huherko.FakeSmtp.exe";
        public static readonly Version MinimumPowerShell = new Version(7, 4);
        public const int MinimumWindowsBuild = 17763; // Windows 10 1809 / Windows Server 2019
        public const string PowerShellDownloadUrl = "https://aka.ms/powershell-release?tag=lts";
        /// <summary>Wariant instalatora zależny od frameworka (FAKESMTP_REQUIRE_DOTNET=1): wymagany jest .NET 11 (wersja stabilna).</summary>
        public const int RequiredDotnetMajor = 11;
        public const string DotnetDownloadUrl = "https://dotnet.microsoft.com/download/dotnet/11.0";

        public static List<PrerequisiteResult> Check(ISystemProbe probe, InstallerConfig config, bool isAdmin, bool adminBlocking,
            bool upgradeOrMaintenance, bool requireDotnet = false)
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

            if (requireDotnet)
            {
                foreach (var (fx, label) in new[] { ("Microsoft.NETCore.App", ".NET Runtime 11 (x64)"), ("Microsoft.AspNetCore.App", "ASP.NET Core Runtime 11 (x64)") })
                {
                    string best = FindBestRuntime(probe.GetInstalledFrameworkVersions(fx));
                    results.Add(new PrerequisiteResult
                    {
                        Name = label,
                        Ok = best != null,
                        Detail = best != null
                            ? "wersja " + best
                            : "nie znaleziono; zainstaluj \"ASP.NET Core Runtime 11 - Windows Hosting Bundle\" albo \"ASP.NET Core Runtime 11 (x64)\" i \".NET Runtime 11 (x64)\" ze strony " + DotnetDownloadUrl + " i kliknij Sprawdź ponownie",
                        ErrorCode = InstallerErrors.MissingDotnetRuntime,
                        DownloadUrl = DotnetDownloadUrl,
                    });
                }
            }

            var pwsh = probe.FindPowerShell(config?.PwshPath);
            bool pwshOk = pwsh.HasValue && pwsh.Value.Version >= MinimumPowerShell;
            results.Add(new PrerequisiteResult
            {
                Name = $"PowerShell {MinimumPowerShell.Major}.{MinimumPowerShell.Minor} lub nowszy (pwsh.exe)",
                Ok = pwshOk,
                Detail = pwsh.HasValue
                    ? $"wersja {pwsh.Value.Version} w {pwsh.Value.Path}{(pwshOk ? string.Empty : " - za stara")}"
                    : "nie znaleziono na tym komputerze (sprawdzono rejestr, C:\\Program Files\\PowerShell\\* i PATH; Windows PowerShell 5.1 nie wystarcza). Zainstaluj PowerShell 7 LTS (MSI x64) ze strony " + PowerShellDownloadUrl + " i kliknij Sprawdź ponownie",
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
                        : $"usługa istnieje, ale uruchamia {exe ?? imagePath}; odinstaluj ją (deploy\\uninstall-service.ps1, z -KeepData, żeby zachować dane) albo instaluj do tego samego katalogu (INSTALLDIR)",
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
                    Name = "Wolne porty (" + string.Join(", ", ports.Select(p => $"{p.Name} {p.Port}")) + ")",
                    Ok = busy.Count == 0,
                    Detail = busy.Count == 0 ? "wolne" : "zajęte przez: " + string.Join("; ", busy.Select(p => p.Text)) +
                        ". Zatrzymaj ten program lub usługę (usługi: services.msc; port 25 zajmuje często IIS SMTP albo Exchange), wybierz inne porty w kreatorze (SMTP_PORT, IMAP_PORT, POP3_PORT, WEB_URLS) albo użyj SKIP_PORT_CHECK=1, aby pominąć sprawdzenie" +
                        (busy.Any(p => p.Own) ? ". Uwaga: port zajmuje " + ServiceExeName + " - prawdopodobnie ta aplikacja jest już zainstalowana lub uruchomiona ręcznie" : string.Empty) +
                        (busy.Any(p => p.Port == 443) ? ". Port 443 (HTTPS panelu) zwykle zajmuje IIS albo inny serwer WWW: zatrzymaj go, ustaw WEB_HTTPS=0 albo podaj WEB_URLS z innym portem https" : string.Empty),
                    ErrorCode = InstallerErrors.PortInUse,
                });
            }

            return results;
        }

        /// <summary>Najwyższa stabilna (bez -preview/-rc) wersja 11.x z listy albo null.</summary>
        public static string FindBestRuntime(IEnumerable<string> versions)
        {
            Version best = null;
            foreach (string v in versions ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(v) || v.IndexOf('-') >= 0) continue;
                if (!Version.TryParse(v, out var parsed) || parsed.Major != RequiredDotnetMajor) continue;
                if (best == null || parsed > best) best = parsed;
            }

            return best?.ToString();
        }

        /// <summary>Czy proces na porcie to nasz program (tylko do podpowiedzi w komunikacie, nie zmienia wyniku sprawdzenia).</summary>
        public static bool IsOwnProcess(PortOwner owner, string installDir)
        {
            if (owner == null || string.IsNullOrWhiteSpace(owner.Path)) return false;
            if (string.Equals(System.IO.Path.GetFileName(owner.Path), ServiceExeName, StringComparison.OrdinalIgnoreCase)) return true;
            return !string.IsNullOrEmpty(installDir) && owner.Path.StartsWith(installDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string Describe(PortOwner o) =>
            string.IsNullOrEmpty(o.Path) ? $"{o.ProcessName ?? "proces"}, PID {o.Pid}" : $"{o.Path}, PID {o.Pid}";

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
