using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp.Server.Audit
{
    public enum AuditOutcome
    {
        Success,
        Failure,
        Denied,
    }

    /// <summary>Kanały, z których przychodzi zdarzenie.</summary>
    public static class AuditChannels
    {
        public const string Web = "Web";
        public const string Imap = "IMAP";
        public const string Pop3 = "POP3";
        public const string Cli = "CLI";

        /// <summary>O2 (ADR-042): żądanie API uwierzytelnione tokenem (Authorization: Bearer).</summary>
        public const string Api = "API";
        public const string System = "System";
    }

    /// <summary>Typy celów zdarzeń.</summary>
    public static class AuditTargets
    {
        public const string User = "User";
        public const string Listener = "Listener";
        public const string Settings = "Settings";
        public const string Message = "Message";
        public const string Mailbox = "Mailbox";
        public const string Folder = "Folder";
        public const string AuditLog = "AuditLog";
        public const string ApiToken = "ApiToken";
        public const string TlsCertificate = "TlsCertificate";
        public const string Branding = "Branding";
        public const string RelayRules = "RelayRules";
        public const string UserGroup = "UserGroup";
        public const string MailRule = "MailRule";
        public const string ExportJob = "ExportJob";
        public const string ExportTemplate = "ExportTemplate";
        public const string AclObjectGroup = "AclObjectGroup";
    }

    /// <summary>
    /// Nazwy zdarzeń audytu (etap 14, ADR-033). Pierwszy człon to kategoria. Lista jest zamknięta: API filtruje po
    /// tych wartościach, a UI pokazuje je w filtrze.
    /// </summary>
    public static class AuditActions
    {
        public const string LoginSucceeded = "auth.login.succeeded";
        public const string LoginFailed = "auth.login.failed";

        /// <summary>ADR-063: logowanie przez Microsoft Entra ID odrzucone (brak powiązania, zły dzierżawca, konto wyłączone, błąd tokenu).</summary>
        public const string EntraLoginDenied = "auth.entra.login_denied";
        public const string EntraSettingsUpdated = "auth.entra.settings_updated";
        /// <summary>ADR-072: dodanie, zmiana i usunięcie konfiguracji dzierżawcy Entra ID.</summary>
        public const string EntraTenantCreated = "auth.entra.tenant_created";
        public const string EntraTenantUpdated = "auth.entra.tenant_updated";
        public const string EntraTenantDeleted = "auth.entra.tenant_deleted";
        /// <summary>ADR-100: the program created its application in the tenant of the customer.</summary>
        public const string EntraAppRegistered = "auth.entra.app_registered";
        public const string EntraLinkSet = "auth.entra.link_set";
        public const string EntraLinkRemoved = "auth.entra.link_removed";
        /// <summary>Próba logowania w czasie blokady konta (hasło nie było sprawdzane).</summary>
        public const string LoginRejectedLockedOut = "auth.login.locked";
        /// <summary>Konto zablokowane po przekroczeniu limitu nieudanych prób.</summary>
        public const string AccountLockedOut = "auth.lockout";
        public const string Logout = "auth.logout";
        public const string PasswordChanged = "auth.password.changed";
        public const string PasswordChangeFailed = "auth.password.change_failed";
        public const string BootstrapAdminCreated = "auth.bootstrap.admin_created";

        public const string UserCreated = "user.created";
        public const string UserUpdated = "user.updated";
        public const string UserPasswordReset = "user.password_reset";
        public const string UserUnlocked = "user.unlocked";
        public const string UserLegacyImported = "user.legacy_imported";

        /// <summary>O7 (ADR-039): odzyskanie dostępu administratora z wiersza poleceń.</summary>
        public const string UserAdminRecovered = "user.admin_recovered";
        public const string UserDeleted = "user.deleted";

        // ADR-053: grupy użytkowników.
        public const string UserGroupCreated = "user_group.created";
        public const string UserGroupUpdated = "user_group.updated";
        public const string UserGroupDeleted = "user_group.deleted";
        public const string UserGroupMembersReplaced = "user_group.members_replaced";

        // ADR-055: grupy obiektów ACL.
        public const string AclObjectGroupCreated = "acl_object.created";
        public const string AclObjectGroupUpdated = "acl_object.updated";
        public const string AclObjectGroupDeleted = "acl_object.deleted";

        /// <summary>O2 (ADR-042): tokeny API.</summary>
        public const string ApiTokenCreated = "api_token.created";
        public const string ApiTokenRevoked = "api_token.revoked";
        public const string ApiTokenDenied = "api_token.denied";

        /// <summary>ADR-077: administrator unieważnił wszystkie aktywne tokeny konta (reset).</summary>
        public const string ApiTokenReset = "api_token.reset";

        /// <summary>ADR-077: administrator zmienił długość albo ważność nowych tokenów API.</summary>
        public const string ApiTokenSettingsUpdated = "settings.api_tokens.updated";
        /// <summary>ADR-076: passkeys (WebAuthn) jako drugi składnik logowania kont lokalnych.</summary>
        public const string PasskeyRegistered = "passkey.registered";
        public const string PasskeyRegistrationFailed = "passkey.registration_failed";
        public const string PasskeyRemoved = "passkey.removed";
        public const string PasskeyReset = "passkey.reset";
        public const string PasskeyLoginSucceeded = "passkey.login.succeeded";
        public const string PasskeyLoginFailed = "passkey.login.failed";

        /// <summary>ADR-078: globalne wymaganie passkey zmienione przez administratora.</summary>
        public const string PasskeySettingsUpdated = "settings.passkeys.updated";

        public const string AccessRulesReplaced = "acl.rules.replaced";

        public const string ListenerCreated = "listener.created";
        public const string ListenerUpdated = "listener.updated";
        public const string ListenerDeleted = "listener.deleted";

        public const string SettingsUpdated = "settings.updated";
        public const string RelayEnabledChanged = "settings.relay.enabled_changed";

        /// <summary>ADR-047: certyfikat TLS wgrany w panelu administratora (sukces albo odrzucona próba).</summary>
        public const string TlsCertificateReplaced = "settings.tls_certificate.replaced";
        public const string TlsCertificateRestored = "settings.tls_certificate.restored";

        /// <summary>ADR-052: administrator zmienił HTTPS panelu WWW albo przekierowanie http na https.</summary>
        public const string WebHttpsChanged = "settings.web_https.changed";

        /// <summary>ADR-071: branding instancji (nazwa, logo, przywrócenie domyślnego).</summary>
        public const string BrandingNameChanged = "settings.branding.name_changed";
        public const string BrandingLogoSet = "settings.branding.logo_set";
        public const string BrandingLogoRemoved = "settings.branding.logo_removed";
        public const string BrandingReset = "settings.branding.reset";

        /// <summary>ADR-048: administrator zapisał listę reguł relay.</summary>
        public const string RelayRulesReplaced = "settings.relay.rules_replaced";

        public const string MessageDeleted = "message.deleted";
        public const string MessageTrashed = "message.trashed";

        /// <summary>ADR-060: reguły poczty użytkownika (zapis, zmiana, usunięcie, uruchomienie na istniejących wiadomościach).</summary>
        public const string MailRuleCreated = "mail_rule.created";
        public const string MailRuleUpdated = "mail_rule.updated";
        public const string MailRuleDeleted = "mail_rule.deleted";
        public const string MailRuleRun = "mail_rule.run";
        public const string MailboxMessagesDeleted = "message.deleted_all";
        public const string FolderDeleted = "message.folder_deleted";
        public const string MessageRelayed = "message.relayed";

        /// <summary>ADR-049: import pliku .eml do wybranej skrzynki i folderu.</summary>
        public const string MessageImported = "message.imported";
        public const string MessageExported = "message.exported";

        /// <summary>ADR-089: właściciel zaimportowanej wiadomości nadał albo cofnął dostęp użytkownikom i grupom.</summary>
        public const string MessageShared = "message.shared";
        public const string MessageShareRevoked = "message.share_revoked";

        /// <summary>ADR-082: dawne wpisy odczytu przez administratora (od ADR-088 odczyty są w osobnym logu; stałą zostawiono dla starych wierszy).</summary>
        public const string MessageAdminRead = "message.admin_read";
        public const string MessagesPurgedByRetention = "message.retention_purged";
        /// <summary>Zajętość przekroczyła limit miejsca (zapisywane przy przejściu w stan przekroczenia).</summary>
        public const string StorageLimitExceeded = "message.storage_limit_exceeded";

        /// <summary>ADR-064: eksport wiadomości (utworzenie zadania, wynik, pobranie, usunięcie pliku, uprawnienia i szablony). Bez treści wiadomości.</summary>
        public const string ExportCreated = "export.created";
        public const string ExportCompleted = "export.completed";
        public const string ExportFailed = "export.failed";
        public const string ExportCancelled = "export.cancelled";
        public const string ExportDownloaded = "export.downloaded";
        public const string ExportDeleted = "export.deleted";
        public const string ExportDenied = "export.denied";
        public const string ExportPermissionsChanged = "export.permissions_changed";
        public const string ExportTemplateSaved = "export.template_saved";
        public const string ExportTemplateDeleted = "export.template_deleted";

        public const string AuditPurgedByRetention = "audit.retention_purged";
        public const string AuditExported = "audit.exported";

        /// <summary>ADR-088: retencja usunęła stare wpisy logu odczytów; eksport logu odczytów.</summary>
        public const string ReadLogPurgedByRetention = "audit.read_log_purged";
        public const string ReadLogExported = "audit.read_log_exported";

        public static IReadOnlyList<string> All { get; } = typeof(AuditActions)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue())
            .OrderBy(a => a, StringComparer.Ordinal)
            .ToArray();

        public static IReadOnlyList<string> Categories { get; } = All.Select(CategoryOf).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray();

        public static string CategoryOf(string action)
        {
            if (string.IsNullOrEmpty(action))
            {
                return "other";
            }

            int dot = action.IndexOf('.');
            return dot > 0 ? action[..dot] : action;
        }
    }

    /// <summary>
    /// Szczegóły zdarzenia: płaski słownik nazw → wartości prostych (tekst, liczba, bool, data) albo list tekstów.
    /// Klucze wyglądające na sekrety (hasło, token, hash, stamp, klucz, cookie, sekret, poświadczenia) są odrzucane
    /// wyjątkiem, więc pomyłka programisty kończy się błędem testu, a nie wyciekiem do audytu. Wartości tekstowe są
    /// przycinane do <see cref="MaxStringLength"/>, listy do <see cref="MaxListItems"/> pozycji.
    /// </summary>
    public sealed class AuditDetails : IEnumerable<KeyValuePair<string, object>>
    {
        public const int MaxStringLength = 300;
        public const int MaxListItems = 50;

        private static readonly Regex ForbiddenKey = new(
            "pass|pwd|secret|token|hash|stamp|key|cookie|credential|otp|salt|privat",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex AllowedKeyShape = new("^[A-Za-z][A-Za-z0-9]{0,47}$", RegexOptions.CultureInvariant);

        private readonly Dictionary<string, object> values = new(StringComparer.Ordinal);

        public int Count => values.Count;

        public static bool IsForbiddenKey(string key) => key == null || ForbiddenKey.IsMatch(key);

        /// <summary>Dodaje wartość. Null jest pomijany. Rzuca <see cref="ArgumentException"/> dla klucza wyglądającego na sekret.</summary>
        public AuditDetails Add(string key, object value)
        {
            if (key == null || !AllowedKeyShape.IsMatch(key))
            {
                throw new ArgumentException($"Audit detail key '{key}' must be a short alphanumeric name.", nameof(key));
            }

            if (IsForbiddenKey(key))
            {
                throw new ArgumentException($"Audit detail key '{key}' looks like a secret and cannot be recorded.", nameof(key));
            }

            if (value == null)
            {
                return this;
            }

            values[key] = Sanitize(value);
            return this;
        }

        private static object Sanitize(object value)
        {
            switch (value)
            {
                case string s:
                    return Truncate(s);
                case bool or int or long or short or byte or double or decimal or float:
                    return value;
                case Guid g:
                    return g.ToString();
                case DateTime d:
                    return DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind).ToUniversalTime().ToString("o");
                case Enum e:
                    return e.ToString();
                case IEnumerable<string> list:
                    return TruncateList(list);
                case IEnumerable enumerable:
                    return TruncateList(enumerable.Cast<object>().Select(o => o?.ToString()));
                default:
                    return Truncate(value.ToString());
            }
        }

        private static string[] TruncateList(IEnumerable<string> items)
        {
            var list = items.Where(i => i != null).Select(Truncate).ToList();
            if (list.Count > MaxListItems)
            {
                int more = list.Count - MaxListItems;
                list = list.Take(MaxListItems).ToList();
                list.Add($"… (+{more})");
            }

            return list.ToArray();
        }

        private static string Truncate(string s)
        {
            if (s == null)
            {
                return null;
            }

            // Znaki sterujące (np. CR/LF) nie trafiają do audytu: nie da się nimi podrobić wierszy eksportu.
            var cleaned = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            return cleaned.Length <= MaxStringLength ? cleaned : cleaned[..MaxStringLength] + "…";
        }

        public string ToJson() => values.Count == 0 ? null : JsonSerializer.Serialize(values);

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Zdarzenie do zapisania. Aktor, kanał i adres IP uzupełnia <see cref="AuditLog"/> z bieżącego żądania HTTP,
    /// gdy nie zostały podane (IMAP, POP3 i procesy wewnętrzne podają je jawnie).
    /// </summary>
    public sealed class AuditEntry
    {
        public AuditEntry(string action, AuditOutcome outcome = AuditOutcome.Success)
        {
            Action = action ?? throw new ArgumentNullException(nameof(action));
            Outcome = outcome;
        }

        public string Action { get; }

        public AuditOutcome Outcome { get; set; }

        public Guid? ActorUserId { get; set; }

        public string ActorName { get; set; }

        /// <summary>
        /// Aktor nieznany (np. nieudane logowanie: hasło niepotwierdzone). <see cref="AuditLog"/> nie podstawia wtedy
        /// zalogowanego użytkownika bieżącego żądania.
        /// </summary>
        public bool ActorUnknown { get; set; }

        /// <summary>Zdarzenie procesu wewnętrznego (retencja, start): aktor <c>system</c>, bez danych żądania HTTP.</summary>
        public bool IsSystem { get; set; }

        public string Channel { get; set; }

        public string SourceIp { get; set; }

        public string TargetType { get; set; }

        public string TargetId { get; set; }

        public string TargetName { get; set; }

        public AuditDetails Details { get; } = new AuditDetails();

        public AuditEntry Actor(Guid? userId, string userName)
        {
            ActorUserId = userId;
            ActorName = userName;
            return this;
        }

        public AuditEntry Source(string channel, string sourceIp)
        {
            Channel = channel;
            SourceIp = sourceIp;
            return this;
        }

        public AuditEntry Target(string type, object id, string name = null)
        {
            TargetType = type;
            TargetId = id?.ToString();
            TargetName = name;
            return this;
        }

        public AuditEntry With(string key, object value)
        {
            Details.Add(key, value);
            return this;
        }

        public static AuditEntry System(string action, AuditOutcome outcome = AuditOutcome.Success) =>
            new AuditEntry(action, outcome) { IsSystem = true, Channel = AuditChannels.System, ActorName = "system" };
    }
}
