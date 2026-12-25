using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Publiczne właściwości MSI (cicha instalacja: msiexec /i ... WŁAŚCIWOŚĆ=wartość) i ich zamiana na parametry
    /// deploy\install-service.ps1. Pusta właściwość = "nie zmieniaj" (pierwsza instalacja: wartość domyślna skryptu,
    /// aktualizacja: wartość z poprzedniej instalacji). Bez zależności od Windows Installer, testowane w CustomActions.Tests.
    /// </summary>
    public sealed class InstallerConfig
    {
        public static readonly string[] PropertyNames =
        {
            "INSTALLDIR", "DATADIR", "SERVICE_ACCOUNT", "SMTP_PORT", "ENABLE_IMAP", "IMAP_PORT", "ENABLE_POP3", "POP3_PORT",
            "LISTEN_ADDRESS", "WEB_URLS", "FIREWALL_REMOTE_ADDRESSES", "FIREWALL_PROFILES", "SKIP_FIREWALL", "ADMIN_USER",
            "ADMIN_PASSWORD", "START_SERVICE", "SKIP_PORT_CHECK", "PWSH_PATH", "TLS_PFX_FILE", "TLS_PFX_PASSWORD", "TLS_MODE", "WEB_HTTPS", "WEB_HTTPS_REDIRECT",
        };

        private static readonly string[] TlsModes = { "None", "StartTls", "ImplicitTls" };

        /// <summary>
        /// stdin (hasło z polskimi znakami) i stdout (komunikaty do logu MSI) w UTF-8, a nie w stronie kodowej OEM;
        /// kolory ANSI wyłączone, żeby log MSI był czytelny.
        /// </summary>
        public const string EncodingPrologue = "[Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); $PSStyle.OutputRendering = 'PlainText'; ";

        private static readonly Regex WebUrlPattern = new Regex(@"^https?://(\*|\+|\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9.-]+)(:(?<port>\d{1,5}))?/?$", RegexOptions.CultureInvariant);
        private static readonly string[] ForbiddenRemote = { "any", "internet", "0.0.0.0/0", "::/0", "*" };
        private static readonly string[] Profiles = { "Domain", "Private", "Public" };

        public string InstallDir { get; private set; }
        public string DataDir { get; private set; }
        public string ServiceAccount { get; private set; }
        public int? SmtpPort { get; private set; }
        public bool? EnableImap { get; private set; }
        public int? ImapPort { get; private set; }
        public bool? EnablePop3 { get; private set; }
        public int? Pop3Port { get; private set; }
        public string ListenAddress { get; private set; }
        public string WebUrls { get; private set; }
        public IReadOnlyList<string> FirewallRemoteAddresses { get; private set; } = Array.Empty<string>();
        public IReadOnlyList<string> FirewallProfiles { get; private set; } = Array.Empty<string>();
        public bool SkipFirewall { get; private set; }
        /// <summary>Stały login pierwszego administratora (nie da się go zmienić w kreatorze ani we właściwościach).</summary>
        public const string FixedAdminUser = "admin";

        /// <summary>Login administratora albo pusty tekst, gdy brak ADMIN_PASSWORD (skrypt tworzy wtedy konto z wygenerowanym hasłem, ADR-097).</summary>
        public string AdminUser { get; private set; }

        /// <summary>Wartość ADMIN_USER podana przez użytkownika; ignorowana, tylko do logu.</summary>
        public string IgnoredAdminUser { get; private set; } = string.Empty;
        public string AdminPassword { get; private set; }
        public bool StartService { get; private set; } = true;
        public bool SkipPortCheck { get; private set; }
        public string PwshPath { get; private set; }
        public string TlsPfxFile { get; private set; }
        public string TlsPfxPassword { get; private set; }
        public string TlsMode { get; private set; }
        public bool? WebHttps { get; private set; }
        public bool? WebHttpsRedirect { get; private set; }

        /// <summary>Wczytuje i sprawdza właściwości. Błędy nie przerywają wczytywania, żeby zgłosić wszystkie naraz.</summary>
        public static InstallerConfig Parse(Func<string, string> getProperty, List<InstallerError> errors)
        {
            string Get(string name) => (getProperty(name) ?? string.Empty).Trim();
            var c = new InstallerConfig();

            c.InstallDir = Get("INSTALLDIR");
            if (c.InstallDir.Length == 0 || !IsRootedWindowsPath(c.InstallDir))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"INSTALLDIR must be a full path (for example C:\\Program Files\\HuherkoFakeSMTP), got '{c.InstallDir}'."));
            }
            else if (IsProtectedDirectory(c.InstallDir))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"INSTALLDIR cannot be the root of a drive or a system directory ('{c.InstallDir}'); give a separate subdirectory."));
            }

            c.DataDir = Get("DATADIR");
            if (c.DataDir.Length > 0)
            {
                if (!IsRootedWindowsPath(c.DataDir))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"DATADIR must be a full path, got '{c.DataDir}'."));
                }
                else if (c.InstallDir.Length > 0 && IsSameOrInside(c.DataDir, c.InstallDir))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, "DATADIR cannot be inside the program directory (INSTALLDIR)."));
                }
                else if (IsProtectedDirectory(c.DataDir))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"DATADIR cannot be the root of a drive or a system directory ('{c.DataDir}'); give a separate subdirectory."));
                }
            }

            c.ServiceAccount = Get("SERVICE_ACCOUNT");
            if (c.ServiceAccount.Length > 0 && !IsSupportedServiceAccount(c.ServiceAccount, out string accountError))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, accountError));
            }

            c.SmtpPort = ParsePort(Get("SMTP_PORT"), "SMTP_PORT", errors);
            c.EnableImap = ParseTriState(Get("ENABLE_IMAP"), "ENABLE_IMAP", errors);
            c.ImapPort = ParsePort(Get("IMAP_PORT"), "IMAP_PORT", errors);
            c.EnablePop3 = ParseTriState(Get("ENABLE_POP3"), "ENABLE_POP3", errors);
            c.Pop3Port = ParsePort(Get("POP3_PORT"), "POP3_PORT", errors);

            c.ListenAddress = Get("LISTEN_ADDRESS");
            if (c.ListenAddress.Length > 0 && !IPAddress.TryParse(c.ListenAddress, out _))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"LISTEN_ADDRESS must be an IP address (for example 0.0.0.0 or 192.168.1.10), got '{c.ListenAddress}'."));
            }

            c.WebUrls = Get("WEB_URLS");
            foreach (string url in SplitList(c.WebUrls, ';'))
            {
                var m = WebUrlPattern.Match(url);
                if (!m.Success || (m.Groups["port"].Success && !IsPort(m.Groups["port"].Value)))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"WEB_URLS: '{url}' is not an http(s)://host:port address (separate several addresses with a semicolon)."));
                }
            }

            c.FirewallRemoteAddresses = SplitList(Get("FIREWALL_REMOTE_ADDRESSES"), ',', ';');
            foreach (string a in c.FirewallRemoteAddresses)
            {
                if (ForbiddenRemote.Contains(a.ToLowerInvariant()))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"FIREWALL_REMOTE_ADDRESSES: '{a}' opens the service to everyone; give subnets (for example 10.0.0.0/8), LocalSubnet or Intranet."));
                }
                else if (!Regex.IsMatch(a, @"^[A-Za-z0-9.:/\-]+$"))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"FIREWALL_REMOTE_ADDRESSES: invalid entry '{a}'."));
                }
            }

            c.FirewallProfiles = SplitList(Get("FIREWALL_PROFILES"), ',', ';')
                .Select(p => Profiles.FirstOrDefault(x => x.Equals(p, StringComparison.OrdinalIgnoreCase)) ?? p).ToList();
            foreach (string p in c.FirewallProfiles.Where(p => !Profiles.Contains(p)))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"FIREWALL_PROFILES: unknown profile '{p}' (Domain, Private, Public)."));
            }

            c.SkipFirewall = ParseTriState(Get("SKIP_FIREWALL"), "SKIP_FIREWALL", errors) == true;
            if (c.SkipFirewall && c.FirewallRemoteAddresses.Count > 0)
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, "Give SKIP_FIREWALL=1 or FIREWALL_REMOTE_ADDRESSES, not both."));
            }

            c.StartService = ParseTriState(Get("START_SERVICE"), "START_SERVICE", errors) != false;
            c.SkipPortCheck = ParseTriState(Get("SKIP_PORT_CHECK"), "SKIP_PORT_CHECK", errors) == true;
            c.PwshPath = Get("PWSH_PATH");

            // Login pierwszego administratora jest stały (ADR-067): ADMIN_USER z wiersza poleceń jest ignorowany, a administrator
            // dostaje hasło z ADMIN_PASSWORD albo, gdy go nie podano, jednorazowe hasło w pliku w katalogu danych (ADR-097).
            c.IgnoredAdminUser = Get("ADMIN_USER");
            // Hasła nie przycinamy: spacje na brzegach odrzuci polityka haseł z czytelnym komunikatem.
            c.AdminPassword = getProperty("ADMIN_PASSWORD") ?? string.Empty;
            c.AdminUser = c.AdminPassword.Length > 0 ? FixedAdminUser : string.Empty;
            if (c.AdminUser.Length > 0)
            {
                foreach (string e in new PasswordPolicy().Validate(c.AdminPassword, c.AdminUser))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidAdminAccount, "ADMIN_PASSWORD: " + e));
                }

                if (c.AdminPassword.IndexOf('\n') >= 0 || c.AdminPassword.IndexOf('\r') >= 0)
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidAdminAccount, "ADMIN_PASSWORD cannot contain a new line character."));
                }
            }

            // Certyfikat TLS z pliku PFX (opcjonalnie). Zawartość pliku sprawdza PfxCertificateCheck (akcja MSI), tu tylko składnia.
            c.TlsPfxFile = Get("TLS_PFX_FILE");
            c.TlsPfxPassword = getProperty("TLS_PFX_PASSWORD") ?? string.Empty;
            if (c.TlsPfxFile.Length > 0 && !IsRootedWindowsPath(c.TlsPfxFile))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"TLS_PFX_FILE must be the full path of a PFX file (for example C:\\Certificates\\server.pfx), got '{c.TlsPfxFile}'."));
            }

            if (c.TlsPfxFile.Length == 0 && c.TlsPfxPassword.Length > 0)
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, "TLS_PFX_PASSWORD was given without TLS_PFX_FILE."));
            }

            if (c.TlsPfxPassword.IndexOf('\n') >= 0 || c.TlsPfxPassword.IndexOf('\r') >= 0)
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, "TLS_PFX_PASSWORD cannot contain a new line character."));
            }

            string mode = Get("TLS_MODE");
            c.TlsMode = mode.Length == 0 ? string.Empty : TlsModes.FirstOrDefault(m => m.Equals(mode, StringComparison.OrdinalIgnoreCase));
            if (c.TlsMode == null)
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"TLS_MODE must be StartTls, ImplicitTls or None, got '{mode}'."));
                c.TlsMode = string.Empty;
            }

            c.WebHttps = ParseTriState(Get("WEB_HTTPS"), "WEB_HTTPS", errors);
            c.WebHttpsRedirect = ParseTriState(Get("WEB_HTTPS_REDIRECT"), "WEB_HTTPS_REDIRECT", errors);
            if (c.WebHttps == false && c.WebHttpsRedirect == true)
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, "WEB_HTTPS_REDIRECT=1 requires HTTPS of the web panel (WEB_HTTPS cannot be 0)."));
            }

            foreach (var (name, value) in new[] { ("INSTALLDIR", c.InstallDir), ("DATADIR", c.DataDir), ("SERVICE_ACCOUNT", c.ServiceAccount), ("PWSH_PATH", c.PwshPath), ("TLS_PFX_FILE", c.TlsPfxFile) })
            {
                if (value.Any(ch => char.IsControl(ch) || ch == '"'))
                {
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"{name} contains characters that are not allowed (a quotation mark or control characters)."));
                }
            }

            return c;
        }

        /// <summary>Porty, które będą nasłuchiwać po instalacji (do sprawdzenia, czy nie są zajęte).</summary>
        public IReadOnlyList<(string Name, int Port)> GetListeningPorts(bool firstInstall)
        {
            var ports = new List<(string, int)>();
            int? smtp = SmtpPort ?? (firstInstall ? 25 : (int?)null);
            if (smtp.HasValue) ports.Add(("SMTP", smtp.Value));
            if (EnableImap == true || (EnableImap == null && ImapPort.HasValue)) ports.Add(("IMAP", ImapPort ?? 143));
            if (EnablePop3 == true || (EnablePop3 == null && Pop3Port.HasValue)) ports.Add(("POP3", Pop3Port ?? 110));
            foreach (string url in SplitList(WebUrls, ';'))
            {
                var m = WebUrlPattern.Match(url);
                if (!m.Success) continue;
                int port = m.Groups["port"].Success ? int.Parse(m.Groups["port"].Value, CultureInfo.InvariantCulture)
                    : url.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80;
                ports.Add(("WWW", port));
            }

            if (WebUrls.Length == 0 && firstInstall) ports.Add(("WWW", 5000));
            // ADR-052: pierwsza instalacja z certyfikatem PFX włącza https panelu na standardowym porcie 443 (chyba że WEB_HTTPS=0).
            if (WebUrls.Length == 0 && firstInstall && TlsPfxFile.Length > 0 && WebHttps != false) ports.Add(("WWW HTTPS", 443));
            return ports;
        }

        /// <summary>
        /// Polecenie PowerShell uruchamiające install-service.ps1. Wartości są w apostrofach PowerShell (bez interpretacji),
        /// hasła NIGDY nie są częścią polecenia: idą na stdin (-AdminPasswordFromStdin, -TlsCertificatePasswordFromStdin),
        /// w kolejności z <see cref="BuildStandardInput"/>.
        /// </summary>
        public string BuildInstallCommand()
        {
            string deploy = JoinWindows(InstallDir, "deploy");
            var sb = new StringBuilder(EncodingPrologue);
            sb.Append("& ").Append(Quote(JoinWindows(deploy, "install-service.ps1")));
            sb.Append(" -SourcePath ").Append(Quote(InstallDir));
            sb.Append(" -InstallDir ").Append(Quote(InstallDir));
            if (DataDir.Length > 0) sb.Append(" -DataDir ").Append(Quote(DataDir));
            if (ServiceAccount.Length > 0) sb.Append(" -ServiceAccount ").Append(Quote(ServiceAccount));
            if (SmtpPort.HasValue) sb.Append(" -SmtpPort ").Append(SmtpPort.Value.ToString(CultureInfo.InvariantCulture));
            AppendMailProtocol(sb, "Imap", EnableImap, ImapPort);
            AppendMailProtocol(sb, "Pop3", EnablePop3, Pop3Port);
            if (ListenAddress.Length > 0) sb.Append(" -BindAddress ").Append(Quote(ListenAddress));
            if (WebUrls.Length > 0) sb.Append(" -WebUrls ").Append(Quote(WebUrls));
            if (SkipFirewall) sb.Append(" -SkipFirewall");
            if (FirewallRemoteAddresses.Count > 0) sb.Append(" -FirewallRemoteAddress ").Append(string.Join(",", FirewallRemoteAddresses.Select(Quote)));
            if (FirewallProfiles.Count > 0) sb.Append(" -FirewallProfile ").Append(string.Join(",", FirewallProfiles.Select(Quote)));
            if (AdminUser.Length > 0) sb.Append(" -AdminPasswordFromStdin");
            else sb.Append(" -GenerateAdminPassword");
            if (TlsPfxFile.Length > 0) sb.Append(" -TlsCertificatePath ").Append(Quote(TlsPfxFile)).Append(" -TlsCertificatePasswordFromStdin");
            if (TlsMode.Length > 0) sb.Append(" -TlsMode ").Append(Quote(TlsMode));
            if (WebHttps == false) sb.Append(" -DisableWebHttps");
            else
            {
                if (WebHttps == true) sb.Append(" -WebHttps");
                if (WebHttpsRedirect == true) sb.Append(" -WebHttpsRedirect");
                else if (WebHttpsRedirect == false) sb.Append(" -DisableWebHttpsRedirect");
            }
            if (!StartService) sb.Append(" -NoStart");
            sb.Append("; exit $LASTEXITCODE");
            return sb.ToString();
        }

        /// <summary>
        /// Sekrety dla stdin install-service.ps1, każdy w osobnej linii: najpierw hasło administratora (gdy jest ADMIN_PASSWORD),
        /// potem hasło pliku PFX (gdy jest TLS_PFX_FILE; puste = plik bez hasła). null = skrypt nic nie czyta ze stdin.
        /// </summary>
        public string BuildStandardInput()
        {
            var lines = new List<string>();
            if (AdminUser.Length > 0) lines.Add(AdminPassword);
            if (TlsPfxFile.Length > 0) lines.Add(TlsPfxPassword);
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        /// <summary>Polecenie odinstalowania (usługa, zapora, źródło dziennika; pliki programu usuwa MSI).</summary>
        public static string BuildUninstallCommand(string installDir, bool removeData)
        {
            var sb = new StringBuilder(EncodingPrologue);
            sb.Append("& ").Append(Quote(JoinWindows(JoinWindows(installDir, "deploy"), "uninstall-service.ps1")));
            sb.Append(" -InstallDir ").Append(Quote(installDir)).Append(" -KeepProgramFiles -Confirm:$false");
            if (!removeData) sb.Append(" -KeepData");
            sb.Append("; exit $LASTEXITCODE");
            return sb.ToString();
        }

        /// <summary>
        /// Awaryjne sprzątanie w Windows PowerShell 5.1 (gdy brak PowerShell 7): reguły zapory, źródło dziennika zdarzeń
        /// i, bez KEEP_DATA, certyfikat TLS zaimportowany przez instalator (znacznik: przyjazna nazwa) razem z kluczem prywatnym.
        /// </summary>
        public static string BuildFallbackCleanupArguments(bool removeData)
        {
            var sb = new StringBuilder("-NoProfile -NonInteractive -Command \"");
            sb.Append("Remove-NetFirewallRule -Group 'HuherkoFakeSMTP' -ErrorAction SilentlyContinue; ");
            sb.Append("if ([System.Diagnostics.EventLog]::SourceExists('HuherkoFakeSMTP')) { [System.Diagnostics.EventLog]::DeleteEventSource('HuherkoFakeSMTP') }");
            if (removeData)
            {
                sb.Append("; Get-ChildItem Cert:\\LocalMachine\\My | Where-Object { 'Huherko FakeSMTP (imported by the installer)','Huherko FakeSMTP (zaimportowany przez instalator)' -contains $_.FriendlyName } | ");
                sb.Append("ForEach-Object { certutil.exe -delstore My $_.Thumbprint | Out-Null }");
            }
            return sb.Append('"').ToString();
        }

        /// <summary>Tekst w apostrofach PowerShell: apostrof (także typograficzny, który PowerShell też uznaje) jest podwajany.</summary>
        public static string Quote(string value)
        {
            var sb = new StringBuilder("'");
            foreach (char ch in value)
            {
                sb.Append(ch);
                if (ch == '\'' || ch == '\u2018' || ch == '\u2019' || ch == '\u201A' || ch == '\u201B') sb.Append(ch);
            }

            return sb.Append('\'').ToString();
        }

        /// <summary>
        /// Argumenty pwsh.exe: polecenie jako -EncodedCommand (UTF-16 Base64), więc bez problemów z cudzysłowami.
        /// -OutputFormat Text: bez tego pwsh z przekierowanym wyjściem pisze strumienie jako CLIXML.
        /// </summary>
        public static string BuildPwshArguments(string command) =>
            "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command));

        /// <summary>Opis konfiguracji do logu (bez hasła).</summary>
        public string Describe(bool firstInstall)
        {
            string P(int? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "(unchanged)";
            string T(bool? v) => v == null ? "(unchanged)" : v.Value ? "on" : "off";
            string S(string v) => string.IsNullOrEmpty(v) ? "(unchanged)" : v;
            return $"INSTALLDIR={InstallDir}; DATADIR={S(DataDir)}; SERVICE_ACCOUNT={S(ServiceAccount)}; SMTP_PORT={P(SmtpPort)}; " +
                   $"IMAP={T(EnableImap)} port {P(ImapPort)}; POP3={T(EnablePop3)} port {P(Pop3Port)}; LISTEN_ADDRESS={S(ListenAddress)}; " +
                   $"WEB_URLS={S(WebUrls)}; FIREWALL={(SkipFirewall ? "skipped" : string.Join(",", FirewallRemoteAddresses.DefaultIfEmpty("(unchanged)")))}; " +
                   $"PROFILES={string.Join(",", FirewallProfiles.DefaultIfEmpty("(unchanged)"))}; ADMIN_USER={(IgnoredAdminUser.Length > 0 ? "ignored (the administrator login is fixed: " + FixedAdminUser + ")" : FixedAdminUser)}; ADMIN_PASSWORD={(AdminPassword.Length > 0 ? "(given, hidden)" : "(none: a one-time password is generated if there is no administrator yet)")}; " +
                   $"TLS_PFX_FILE={S(TlsPfxFile)}; TLS_PFX_PASSWORD={(TlsPfxPassword.Length > 0 ? "(given, hidden)" : "(none)")}; TLS_MODE={S(TlsMode)}; WEB_HTTPS={T(WebHttps)}; WEB_HTTPS_REDIRECT={T(WebHttpsRedirect)}; " +
                   $"START_SERVICE={(StartService ? 1 : 0)}; first installation={(firstInstall ? "yes" : "no")}";
        }

        private static void AppendMailProtocol(StringBuilder sb, string name, bool? enable, int? port)
        {
            if (enable == false)
            {
                sb.Append(" -Disable").Append(name);
            }
            else if (port.HasValue)
            {
                sb.Append(" -").Append(name).Append("Port ").Append(port.Value.ToString(CultureInfo.InvariantCulture));
            }
            else if (enable == true)
            {
                sb.Append(" -Enable").Append(name);
            }
        }

        private static int? ParsePort(string value, string name, List<InstallerError> errors)
        {
            if (value.Length == 0) return null;
            if (!IsPort(value))
            {
                errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"{name} must be a number from 1 to 65535, got '{value}'."));
                return null;
            }

            return int.Parse(value, CultureInfo.InvariantCulture);
        }

        private static bool IsPort(string value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port >= 1 && port <= 65535;

        private static bool? ParseTriState(string value, string name, List<InstallerError> errors)
        {
            switch (value.ToLowerInvariant())
            {
                case "": return null;
                case "1": case "true": case "yes": case "tak": return true;
                case "0": case "false": case "no": case "nie": return false;
                default:
                    errors.Add(new InstallerError(InstallerErrors.InvalidProperty, $"{name} must be 1 or 0, got '{value}'."));
                    return null;
            }
        }

        private static bool IsSupportedServiceAccount(string account, out string error)
        {
            error = null;
            string a = account.Trim();
            if (Regex.IsMatch(a, @"^(?i)(localsystem|(nt authority\\)?system)$"))
            {
                error = "SERVICE_ACCOUNT: LocalSystem has full rights to the system; use Virtual (default), LocalService, NetworkService or a gMSA (DOMAIN\\account$).";
                return false;
            }

            if (Regex.IsMatch(a, @"^(?i)(virtual|(nt authority\\)?localservice|(nt authority\\)?networkservice|nt service\\[A-Za-z0-9_.-]+)$") || a.EndsWith("$", StringComparison.Ordinal))
            {
                return true;
            }

            error = $"SERVICE_ACCOUNT '{a}': the MSI installer supports accounts without a password (Virtual, LocalService, NetworkService, a gMSA ending with '$'). Set an account with a password with the script install-service.ps1 -ServiceCredential.";
            return false;
        }

        /// <summary>Łączenie ścieżek Windows niezależnie od systemu, na którym działają testy.</summary>
        public static string JoinWindows(string directory, string name) => directory.TrimEnd('\\') + "\\" + name;

        /// <summary>
        /// Katalog, którego instalator nie może przejąć ani usunąć jako katalogu danych: główny katalog dysku lub udziału,
        /// katalog Windows (także jego wnętrze), Program Files, ProgramData, katalogi użytkowników (S11-021).
        /// </summary>
        public static bool IsProtectedDirectory(string path)
        {
            string p = NormalizeWindowsPath(path);
            if (p.Length == 0 || Regex.IsMatch(p, @"^[A-Za-z]:$|^\\\\[^\\]+(\\[^\\]+)?$")) return true;

            string windows = NormalizeWindowsPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            string system = windows.Length > 0 ? windows : @"C:\Windows";
            string drive = system.Substring(0, 2);
            string profile = NormalizeWindowsPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var folders = new[]
            {
                drive + @"\Users", drive + @"\Program Files", drive + @"\Program Files (x86)", drive + @"\ProgramData", profile,
                NormalizeWindowsPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                NormalizeWindowsPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
                NormalizeWindowsPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
            };
            return IsSameOrInside(p, system) || folders.Any(f => f.Length > 0 && string.Equals(f, p, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Bez "." i "..", powtórzonych i końcowych ukośników; działa tak samo na każdym systemie.</summary>
        private static string NormalizeWindowsPath(string path)
        {
            string text = (path ?? string.Empty).Trim().Replace('/', '\\');
            string prefix = text.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : string.Empty;
            var parts = new List<string>();
            foreach (string part in text.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // Windows pomija kropki i spacje na końcu nazwy.
                string name = part == ".." ? part : part.TrimEnd('.', ' ');
                if (name == "..")
                {
                    if (parts.Count > 1) parts.RemoveAt(parts.Count - 1);
                }
                else if (name.Length > 0)
                {
                    parts.Add(name);
                }
            }

            return prefix + string.Join(@"\", parts);
        }

        private static bool IsRootedWindowsPath(string path) => Regex.IsMatch(path, @"^([A-Za-z]:\\|\\\\[^\\]+\\[^\\]+)");

        private static bool IsSameOrInside(string path, string parent)
        {
            string p = path.TrimEnd('\\') + "\\";
            string r = parent.TrimEnd('\\') + "\\";
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<string> SplitList(string value, params char[] separators) =>
            (value ?? string.Empty).Split(separators, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
    }
}
