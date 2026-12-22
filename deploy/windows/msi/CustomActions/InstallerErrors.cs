using System.Collections.Generic;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Numery błędów instalatora MSI. Trafiają do logu MSI (/l*v), do dziennika zdarzeń Application
    /// (źródło MsiInstaller) i do okna błędu w kreatorze, zawsze w postaci "FAKESMTP-&lt;numer&gt;: opis".
    /// msiexec i tak kończy się kodem 1603, więc te numery są sposobem na ustalenie przyczyny (opis w
    /// docs/msi-installer.md). Numery 25xxx leżą w zakresie zarezerwowanym dla autorów pakietów.
    /// </summary>
    public static class InstallerErrors
    {
        // Wymagane komponenty (sprawdzane przed jakąkolwiek zmianą w systemie).
        public const int MissingDotnetRuntime = 25001;
        public const int MissingPowerShell = 25002;
        public const int UnsupportedWindows = 25003;
        public const int NotElevated = 25004;
        public const int PortInUse = 25005;
        public const int ServiceConflict = 25006;

        // Błędne właściwości MSI.
        public const int InvalidProperty = 25010;
        public const int InvalidAdminAccount = 25011;
        public const int MissingAdminPassword = 25012;
        public const int InvalidTlsCertificate = 25013;

        // Wynik install-service.ps1 / uninstall-service.ps1.
        public const int ScriptInvalidParameters = 25020;
        public const int ScriptAdminNotCreated = 25021;
        public const int ScriptVerifyFailed = 25022;
        public const int ScriptFailed = 25023;
        public const int ScriptTimeout = 25024;
        public const int UninstallIncomplete = 25030;

        /// <summary>Kody wyjścia install-service.ps1 → numer błędu MSI.</summary>
        public static int FromInstallScriptExitCode(int exitCode)
        {
            switch (exitCode)
            {
                case 10: return ScriptInvalidParameters;
                case 11: return ScriptAdminNotCreated;
                case 12: return ScriptVerifyFailed;
                default: return ScriptFailed;
            }
        }

        public static readonly IReadOnlyDictionary<int, string> Titles = new Dictionary<int, string>
        {
            [MissingPowerShell] = "PowerShell 7.4 or later is missing",
            [UnsupportedWindows] = "Unsupported Windows version",
            [NotElevated] = "The installation requires administrator rights",
            [PortInUse] = "The port is used by another program",
            [ServiceConflict] = "Conflict with the existing HuherkoFakeSMTP service",
            [InvalidProperty] = "Invalid value of an installer property",
            [InvalidAdminAccount] = "The administrator login or password does not meet the requirements",
            [MissingAdminPassword] = "ADMIN_USER was given without ADMIN_PASSWORD",
            [InvalidTlsCertificate] = "The PFX file with the TLS certificate cannot be used",
            [ScriptInvalidParameters] = "The installation script rejected the parameters",
            [ScriptAdminNotCreated] = "The administrator was not created",
            [ScriptVerifyFailed] = "The check after the installation found errors",
            [ScriptFailed] = "The service installation script failed",
            [ScriptTimeout] = "The installation script did not finish in time",
            [UninstallIncomplete] = "The removal did not delete everything",
        };

        public static string Format(int code, string detail)
        {
            string title = Titles.TryGetValue(code, out var t) ? t : "Error";
            return string.IsNullOrWhiteSpace(detail) ? $"FAKESMTP-{code}: {title}." : $"FAKESMTP-{code}: {title}. {detail}";
        }
    }

    public sealed class InstallerError
    {
        public InstallerError(int code, string detail)
        {
            Code = code;
            Detail = detail;
        }

        public int Code { get; }

        public string Detail { get; }

        public override string ToString() => InstallerErrors.Format(Code, Detail);
    }
}
