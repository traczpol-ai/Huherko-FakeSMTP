using System.Collections.Generic;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Numery błędów instalatora MSI. Trafiają do logu MSI (/l*v), do dziennika zdarzeń Application
    /// (źródło MsiInstaller) i do okna błędu w kreatorze, zawsze w postaci "FAKESMTP-&lt;numer&gt;: opis".
    /// msiexec i tak kończy się kodem 1603, więc te numery są sposobem na ustalenie przyczyny (opis w
    /// docs/pl/instalator-msi.md). Numery 25xxx leżą w zakresie zarezerwowanym dla autorów pakietów.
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
            [MissingDotnetRuntime] = "Brak wymaganego środowiska .NET 11 (ASP.NET Core Runtime 11 x64)",
            [MissingPowerShell] = "Brak PowerShell 7.4 lub nowszego",
            [UnsupportedWindows] = "Nieobsługiwana wersja Windows",
            [NotElevated] = "Instalacja wymaga uprawnień administratora",
            [PortInUse] = "Port jest zajęty przez inny program",
            [ServiceConflict] = "Konflikt z istniejącą usługą HuherkoFakeSMTP",
            [InvalidProperty] = "Błędna wartość właściwości instalatora",
            [InvalidAdminAccount] = "Login albo hasło administratora nie spełnia wymagań",
            [MissingAdminPassword] = "Podano ADMIN_USER bez ADMIN_PASSWORD",
            [InvalidTlsCertificate] = "Plik PFX z certyfikatem TLS nie nadaje się do użycia",
            [ScriptInvalidParameters] = "Skrypt instalacji odrzucił parametry",
            [ScriptAdminNotCreated] = "Nie utworzono administratora",
            [ScriptVerifyFailed] = "Weryfikacja po instalacji wykryła błędy",
            [ScriptFailed] = "Błąd skryptu instalacji usługi",
            [ScriptTimeout] = "Skrypt instalacji nie zakończył się w wyznaczonym czasie",
            [UninstallIncomplete] = "Odinstalowanie nie usunęło wszystkiego",
        };

        public static string Format(int code, string detail)
        {
            string title = Titles.TryGetValue(code, out var t) ? t : "Błąd";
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
