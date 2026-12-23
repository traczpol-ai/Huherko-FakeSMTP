using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using WixToolset.Dtf.WindowsInstaller;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Akcje niestandardowe MSI. Cała logika instalacji usługi jest w deploy\install-service.ps1 i
    /// FakeSmtpDeployment.psm1 (te same skrypty co w paczce zip); tu jest tylko: sprawdzenie wymagań i właściwości,
    /// wywołanie skryptów z właściwymi parametrami (hasło przez stdin) i zamiana wyników na komunikaty MSI.
    /// </summary>
    public static class CustomActions
    {
        private const int GenericErrorId = 25000; // tabela Error: "[2]"
        private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan UninstallTimeout = TimeSpan.FromMinutes(5);

        private static readonly string[] ProtocolsPage = { "SMTP_PORT", "ENABLE_IMAP", "IMAP_PORT", "ENABLE_POP3", "POP3_PORT" };
        private static readonly string[] NetworkPage = { "LISTEN_ADDRESS", "WEB_URLS", "FIREWALL_REMOTE_ADDRESSES", "FIREWALL_PROFILES", "SKIP_FIREWALL" };
        private static readonly string[] TlsPage = { "TLS_PFX_FILE", "TLS_PFX_PASSWORD", "TLS_MODE" };

        // ---------------------------------------------------------------------------------------------------
        // Kreator (DoAction z przycisków). Takie akcje nie mogą pokazywać okien, więc ustawiają właściwości,
        // a dialogi pokazują ich treść (FAKESMTP_PRQ_TEXT, FAKESMTP_UI_ERROR).
        // ---------------------------------------------------------------------------------------------------

        /// <summary>Strona "Wymagane komponenty": lista z [OK]/[BRAK], FAKESMTP_PRQ_OK=1 odblokowuje Dalej.</summary>
        [CustomAction]
        public static ActionResult CheckPrerequisitesUi(Session session)
        {
            var errors = new List<InstallerError>();
            var config = InstallerConfig.Parse(name => session[name], errors);
            bool upgrade = IsUpgradeOrMaintenance(session);
            var results = Prerequisites.Check(new WindowsProbe(session.Log), config, session["AdminUser"] == "1", adminBlocking: false, upgrade);
            bool ok = Prerequisites.AllBlockingOk(results);
            session["FAKESMTP_PRQ_TEXT"] = Prerequisites.ToText(results);
            session["FAKESMTP_PRQ_OK"] = ok ? "1" : "0";
            session["FAKESMTP_PRQ_SUMMARY"] = ok
                ? "All required components are installed. Click Next."
                : "Required components are missing. Install them (link below) and click Check again. Setup does not install them for you.";
            session.Log("Requirements (wizard): " + (ok ? "OK" : "MISSING") + Environment.NewLine + session["FAKESMTP_PRQ_TEXT"]);
            return ActionResult.Success;
        }

        /// <summary>Walidacja strony kreatora wskazanej przez FAKESMTP_UI_PAGE (protocols, network, admin).</summary>
        [CustomAction]
        public static ActionResult ValidateSettingsUi(Session session)
        {
            string page = session["FAKESMTP_UI_PAGE"];
            var errors = new List<InstallerError>();
            var config = InstallerConfig.Parse(name => session[name], errors);

            IEnumerable<InstallerError> relevant;
            switch (page)
            {
                case "protocols":
                    relevant = errors.Where(e => e.Code == InstallerErrors.InvalidProperty && ProtocolsPage.Any(p => e.Detail.StartsWith(p, StringComparison.Ordinal)));
                    break;
                case "network":
                    relevant = errors.Where(e => e.Code == InstallerErrors.InvalidProperty && NetworkPage.Any(p => e.Detail.StartsWith(p, StringComparison.Ordinal) || e.Detail.Contains("SKIP_FIREWALL")));
                    break;
                case "tls":
                    if (session["TLS_CHECK"] == "1" && config.TlsPfxFile.Length == 0)
                    {
                        relevant = new[] { new InstallerError(InstallerErrors.InvalidTlsCertificate, "Choose the PFX file with the certificate (full path) or clear the use of a certificate.") };
                        break;
                    }

                    relevant = errors.Where(e => e.Code == InstallerErrors.InvalidProperty && TlsPage.Any(p => e.Detail.StartsWith(p, StringComparison.Ordinal)))
                        .Concat(PfxCertificateCheck.Validate(config.TlsPfxFile, config.TlsPfxPassword, DateTime.UtcNow, out _)).ToList();
                    break;
                case "admin":
                    relevant = errors.Where(e => e.Code == InstallerErrors.InvalidAdminAccount || e.Code == InstallerErrors.MissingAdminPassword).ToList();
                    if (session["CREATE_ADMIN"] == "1")
                    {
                        if (string.IsNullOrEmpty(session["ADMIN_PASSWORD"]))
                        {
                            relevant = relevant.Concat(new[] { new InstallerError(InstallerErrors.MissingAdminPassword, "Enter the administrator password.") });
                        }

                        if (session["ADMIN_PASSWORD"] != session["ADMIN_PASSWORD_CONFIRM"])
                        {
                            relevant = relevant.Concat(new[] { new InstallerError(InstallerErrors.InvalidAdminAccount, "The password and its confirmation differ.") });
                        }
                    }

                    break;
                default:
                    relevant = errors;
                    break;
            }

            var list = relevant.ToList();
            session["FAKESMTP_UI_ERROR"] = list.Count == 0 ? string.Empty : string.Join(Environment.NewLine, list.Select(e => "- " + e.Detail));
            session["FAKESMTP_UI_VALID"] = list.Count == 0 ? "1" : "0";
            return ActionResult.Success;
        }

        /// <summary>
        /// Przycisk "Przeglądaj..." na stronie certyfikatu TLS: systemowe okno wyboru pliku (MSI ma tylko wybór katalogu).
        /// Wynik trafia do TLS_PFX_FILE; Ui.wxs odświeża pole przez ponowne ustawienie właściwości.
        /// </summary>
        [CustomAction]
        public static ActionResult BrowsePfxUi(Session session)
        {
            string initial = session["TLS_PFX_FILE"];
            string chosen = null;
            var thread = new Thread(() =>
            {
                using (var dialog = new OpenFileDialog
                {
                    Title = "Choose the PFX file with the TLS certificate",
                    Filter = "Certificate with key (*.pfx;*.p12)|*.pfx;*.p12|All files (*.*)|*.*",
                    CheckFileExists = true,
                    RestoreDirectory = true,
                })
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(initial))
                        {
                            dialog.InitialDirectory = Path.GetDirectoryName(initial);
                            dialog.FileName = Path.GetFileName(initial);
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Niepoprawna ścieżka w polu: okno otworzy się w domyślnym katalogu.
                    }

                    if (dialog.ShowDialog(new OwnerWindow(GetForegroundWindow())) == DialogResult.OK) chosen = dialog.FileName;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (chosen != null) session["TLS_PFX_FILE"] = chosen;
            return ActionResult.Success;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private sealed class OwnerWindow : IWin32Window
        {
            public OwnerWindow(IntPtr handle) => Handle = handle;

            public IntPtr Handle { get; }
        }

        // ---------------------------------------------------------------------------------------------------
        // Sekwencja wykonania (także cicha instalacja /qn).
        // ---------------------------------------------------------------------------------------------------

        /// <summary>Przed jakąkolwiek zmianą w systemie: wymagania i wszystkie właściwości. Błąd = koniec (1603) z FAKESMTP-250xx.</summary>
        [CustomAction]
        public static ActionResult ValidateInstall(Session session)
        {
            var errors = new List<InstallerError>();
            var config = InstallerConfig.Parse(name => session[name], errors);
            bool upgrade = IsUpgradeOrMaintenance(session);
            var results = Prerequisites.Check(new WindowsProbe(session.Log), config, session["Privileged"] == "1", adminBlocking: true, upgrade);
            session.Log("Requirements:" + Environment.NewLine + Prerequisites.ToText(results));
            session.Log("Configuration: " + config.Describe(!upgrade));
            errors.AddRange(PfxCertificateCheck.Validate(config.TlsPfxFile, config.TlsPfxPassword, DateTime.UtcNow, out var pfx));
            if (pfx != null)
            {
                session.Log($"TLS certificate: {pfx.Subject}, thumbprint {pfx.Thumbprint}, valid until {pfx.NotAfter:yyyy-MM-dd}{(pfx.ExpiresSoon ? " (expires within 30 days)" : string.Empty)}.");
            }

            var all = results.Where(r => !r.Ok && r.Blocking).Select(r => new InstallerError(r.ErrorCode, r.Name + ": " + r.Detail)).Concat(errors).ToList();
            if (all.Count == 0) return ActionResult.Success;

            ReportErrors(session, all);
            return ActionResult.Failure;
        }

        /// <summary>Przygotowuje dane dla akcji odroczonych (hasła tylko w CustomActionData ukrytej akcji, nigdy w logu).</summary>
        [CustomAction]
        public static ActionResult PrepareInstall(Session session)
        {
            var errors = new List<InstallerError>();
            var config = InstallerConfig.Parse(name => session[name], errors);
            var probe = new WindowsProbe(session.Log);
            var pwsh = probe.FindPowerShell(config.PwshPath);
            bool fresh = probe.GetServiceImagePath(Prerequisites.ServiceName) == null;

            var data = new CustomActionData
            {
                ["Pwsh"] = pwsh?.Path ?? string.Empty,
                ["Command"] = config.BuildInstallCommand(),
                // Hasło administratora i hasło pliku PFX, każde w osobnej linii (InstallerConfig.BuildStandardInput).
                ["Stdin"] = config.BuildStandardInput() ?? string.Empty,
                ["HasStdin"] = config.BuildStandardInput() == null ? "0" : "1",
            };
            session["FakeSmtpInstall"] = data.ToString();

            var rollback = new CustomActionData
            {
                ["Pwsh"] = pwsh?.Path ?? string.Empty,
                ["InstallDir"] = config.InstallDir,
                ["FreshInstall"] = fresh ? "1" : "0",
            };
            session["FakeSmtpInstallRollback"] = rollback.ToString();
            session.Log($"The service installation is prepared (pwsh: {pwsh?.Path ?? "missing"}, new service: {(fresh ? "yes" : "no")}).");
            return ActionResult.Success;
        }

        /// <summary>Odroczona (SYSTEM): install-service.ps1 z parametrami; hasła na stdin.</summary>
        [CustomAction]
        public static ActionResult RunInstall(Session session)
        {
            var data = session.CustomActionData;
            string pwsh = data["Pwsh"];
            string stdin = data["HasStdin"] == "1" ? data["Stdin"] : null;
            session.Log("Running deploy\\install-service.ps1 (pwsh: " + pwsh + ").");

            var result = ScriptRunner.Run(pwsh, data["Command"], stdin, InstallTimeout,
                line => session.Log("  " + line),
                step => ReportProgress(session, step));

            if (result.TimedOut)
            {
                ReportErrors(session, new[] { new InstallerError(InstallerErrors.ScriptTimeout, $"Limit {InstallTimeout.TotalMinutes} min. {result.LastError}") });
                return ActionResult.Failure;
            }

            if (result.ExitCode != 0)
            {
                int code = InstallerErrors.FromInstallScriptExitCode(result.ExitCode);
                ReportErrors(session, new[] { new InstallerError(code, $"Script exit code {result.ExitCode}. {result.LastError}") });
                return ActionResult.Failure;
            }

            session.Log("install-service.ps1 finished successfully.");
            return ActionResult.Success;
        }

        /// <summary>Wycofanie nieudanej PIERWSZEJ instalacji: usuwa usługę, zaporę i źródło dziennika (dane zostają).</summary>
        [CustomAction]
        public static ActionResult RollbackInstall(Session session)
        {
            var data = session.CustomActionData;
            if (data["FreshInstall"] != "1")
            {
                session.Log("Rollback: update of an existing service - the service is kept.");
                return ActionResult.Success;
            }

            RemoveService(session, data["Pwsh"], data["InstallDir"], removeData: false);
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult PrepareUninstall(Session session)
        {
            var probe = new WindowsProbe(session.Log);
            var pwsh = probe.FindPowerShell(session["PWSH_PATH"]);
            var data = new CustomActionData
            {
                ["Pwsh"] = pwsh.HasValue && pwsh.Value.Version >= Prerequisites.MinimumPowerShell ? pwsh.Value.Path : string.Empty,
                ["InstallDir"] = session["INSTALLDIR"],
                // ADR-072: odinstalowanie usuwa też dane, chyba że KEEP_DATA=1 (REMOVE_DATA jest przestarzałe i nic nie zmienia).
                ["RemoveData"] = IsTrue(session["KEEP_DATA"]) ? "0" : "1",
            };
            session["FakeSmtpUninstall"] = data.ToString();
            return ActionResult.Success;
        }

        /// <summary>Odinstalowanie: usługa, zapora, źródło dziennika, dane i certyfikat (chyba że KEEP_DATA=1). Nie blokuje odinstalowania.</summary>
        [CustomAction]
        public static ActionResult RunUninstall(Session session)
        {
            var data = session.CustomActionData;
            RemoveService(session, data["Pwsh"], data["InstallDir"], data["RemoveData"] == "1");
            return ActionResult.Success;
        }

        // ---------------------------------------------------------------------------------------------------

        private static void RemoveService(Session session, string pwsh, string installDir, bool removeData)
        {
            string config = Path.Combine(installDir ?? string.Empty, "deployment.json");
            string dataDir = ReadDataDir(config);
            bool scripted = false;

            if (!string.IsNullOrEmpty(pwsh) && File.Exists(Path.Combine(installDir, "deploy", "uninstall-service.ps1")))
            {
                var result = ScriptRunner.Run(pwsh, InstallerConfig.BuildUninstallCommand(installDir, removeData), null, UninstallTimeout,
                    line => session.Log("  " + line), step => ReportProgress(session, step));
                scripted = !result.TimedOut && result.ExitCode == 0;
                if (!scripted)
                {
                    session.Log(InstallerErrors.Format(InstallerErrors.UninstallIncomplete, $"uninstall-service.ps1: code {result.ExitCode}. {result.LastError} Trying the fallback."));
                }
            }

            if (!scripted)
            {
                // Awaryjnie bez PowerShell 7 (np. odinstalowany wcześniej): sc.exe i Windows PowerShell 5.1 (jest w każdym Windows).
                RunTool(session, "sc.exe", "stop " + Prerequisites.ServiceName);
                RunTool(session, "sc.exe", "delete " + Prerequisites.ServiceName);
                RunTool(session, "powershell.exe", InstallerConfig.BuildFallbackCleanupArguments(removeData));
                if (removeData && !string.IsNullOrEmpty(dataDir) && InstallerConfig.IsProtectedDirectory(dataDir))
                {
                    // S11-021: skrypt odmawia usunięcia takiego katalogu, a próba awaryjna usuwała go mimo to.
                    session.Log(InstallerErrors.Format(InstallerErrors.UninstallIncomplete, $"The data directory {dataDir} was not deleted: it is a system directory or the root of a drive."));
                }
                else if (removeData && !string.IsNullOrEmpty(dataDir) && Directory.Exists(dataDir))
                {
                    try
                    {
                        Directory.Delete(dataDir, true);
                        session.Log("Deleted the data directory " + dataDir);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        session.Log(InstallerErrors.Format(InstallerErrors.UninstallIncomplete, $"The data directory {dataDir} was not deleted: {ex.Message}"));
                    }
                }
            }

            // deployment.json nie jest plikiem MSI (zapisuje go skrypt), więc usuwamy go sami - tylko przy prawdziwym odinstalowaniu.
            try
            {
                if (File.Exists(config)) File.Delete(config);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                session.Log("Not deleted: " + config + ": " + ex.Message);
            }
        }

        private static string ReadDataDir(string deploymentJson)
        {
            try
            {
                if (!File.Exists(deploymentJson)) return null;
                var m = Regex.Match(File.ReadAllText(deploymentJson), "\"dataDir\"\\s*:\\s*\"(?<v>(\\\\.|[^\"\\\\])*)\"");
                return m.Success ? Regex.Unescape(m.Groups["v"].Value) : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return null;
            }
        }

        private static void RunTool(Session session, string file, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(60000);
                    session.Log($"{file} {args.Split(' ')[0]}: code {(p.HasExited ? p.ExitCode : -1)} {output.Trim()}");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                session.Log($"{file}: {ex.Message}");
            }
        }

        private static void ReportProgress(Session session, string step)
        {
            using (var record = new Record(1))
            {
                record[1] = step;
                session.Message(InstallMessage.ActionData, record);
            }
        }

        /// <summary>Jeden komunikat błędu (okno w kreatorze, log i dziennik zdarzeń przy /qn).</summary>
        private static void ReportErrors(Session session, IEnumerable<InstallerError> errors)
        {
            string text = string.Join(Environment.NewLine, errors.Select(e => e.ToString()));
            session.Log(text);
            using (var record = new Record(2))
            {
                record[1] = GenericErrorId;
                record[2] = text;
                session.Message(InstallMessage.Error | (InstallMessage)MessageButtons.OK | (InstallMessage)MessageIcon.Error, record);
            }
        }

        private static bool IsUpgradeOrMaintenance(Session session) =>
            !string.IsNullOrEmpty(session["Installed"]) || !string.IsNullOrEmpty(session["WIX_UPGRADE_DETECTED"]);

        private static bool IsTrue(string value) =>
            new[] { "1", "true", "yes", "tak" }.Contains((value ?? string.Empty).Trim().ToLowerInvariant());
    }
}
