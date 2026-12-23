using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Audit
{
    /// <summary>
    /// Różnica ustawień serwera do audytu (etap 14, ADR-033). Wartości zapisujemy tylko dla pól z białej listy
    /// <see cref="ValueFields"/>; dla pozostałych (hasła, login relay, skrypty walidacji, konfiguracja HTML, konta
    /// SMTP/IMAP) tylko informację, że się zmieniły. Konta: dodane/usunięte loginy i loginy ze zmienionym hasłem.
    /// Nowe pole <c>ApiModel.Server</c> domyślnie trafia do grupy „tylko zmiana”, więc nie wycieknie przez pomyłkę.
    /// </summary>
    public static class SettingsAuditDiff
    {
        /// <summary>Pola, których wartości (stara → nowa) wolno zapisać w audycie.</summary>
        public static readonly IReadOnlySet<string> ValueFields = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(ApiModel.Server.IsRunning),
            nameof(ApiModel.Server.Port),
            nameof(ApiModel.Server.HostName),
            nameof(ApiModel.Server.AllowRemoteConnections),
            nameof(ApiModel.Server.BindAddress),
            nameof(ApiModel.Server.NumberOfMessagesToKeep),
            nameof(ApiModel.Server.NumberOfSessionsToKeep),
            nameof(ApiModel.Server.ImapPort),
            nameof(ApiModel.Server.Pop3Port),
            nameof(ApiModel.Server.ImapTlsMode),
            nameof(ApiModel.Server.Pop3TlsMode),
            nameof(ApiModel.Server.Pop3SecureConnectionRequired),
            nameof(ApiModel.Server.ImapSecureConnectionRequired),
            nameof(ApiModel.Server.DisableMessageSanitisation),
            nameof(ApiModel.Server.TlsMode),
            nameof(ApiModel.Server.AuthenticationRequired),
            nameof(ApiModel.Server.SecureConnectionRequired),
            nameof(ApiModel.Server.DisableIPv6),
            nameof(ApiModel.Server.MaxMessageSize),
            nameof(ApiModel.Server.MessageRetentionDays),
            nameof(ApiModel.Server.MessageRetentionMaxStorageMb),
            nameof(ApiModel.Server.MessageRetentionOverflowAction),
            nameof(ApiModel.Server.AuditRetentionDays),
            nameof(ApiModel.Server.FileLogEnabled),
            nameof(ApiModel.Server.FileLogFormat),
            nameof(ApiModel.Server.FileLogRetentionDays),
            nameof(ApiModel.Server.FileLogMaxFileSizeMb),
            nameof(ApiModel.Server.FileLogMaxTotalSizeMb),
            nameof(ApiModel.Server.RelayEnabled),
            nameof(ApiModel.Server.RelayAutomaticEmails),
            nameof(ApiModel.Server.WebAuthenticationRequired),
            nameof(ApiModel.Server.DeliverMessagesToUsersDefaultMailbox),
            nameof(ApiModel.Server.DesktopMinimiseToTrayIcon),
            nameof(ApiModel.Server.SmtpAllowAnyCredentials),
            nameof(ApiModel.Server.SmtpEnabledAuthTypesWhenSecureConnection),
            nameof(ApiModel.Server.SmtpEnabledAuthTypesWhenNotSecureConnection),
            nameof(ApiModel.Server.DisableHtmlValidation),
            nameof(ApiModel.Server.DisableHtmlCompatibilityCheck),
            nameof(ApiModel.Server.OAuth2Authority),
            nameof(ApiModel.Server.OAuth2Audience),
            nameof(ApiModel.Server.OAuth2Issuer),
        };

        /// <summary>Pola tylko do odczytu albo opisujące bieżącego użytkownika: nie są ustawieniami.</summary>
        private static readonly IReadOnlySet<string> IgnoredFields = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(ApiModel.Server.SettingsAreEditable),
            nameof(ApiModel.Server.LockedSettings),
            nameof(ApiModel.Server.Exception),
            nameof(ApiModel.Server.RelayExternalDeliveryAllowed),
            nameof(ApiModel.Server.IsDesktopApp),
            nameof(ApiModel.Server.FileLogDirectory),
            nameof(ApiModel.Server.CurrentUserName),
            nameof(ApiModel.Server.CurrentUserDefaultMailboxName),
        };

        public sealed class Result
        {
            public List<string> ChangedFields { get; } = new();

            /// <summary>Opis zmian: <c>Pole: stara → nowa</c> albo <c>Pole: changed</c>.</summary>
            public List<string> Changes { get; } = new();

            public List<string> AccountsAdded { get; } = new();

            public List<string> AccountsRemoved { get; } = new();

            /// <summary>Loginy kont SMTP/IMAP z <c>ServerOptions.Users</c>, którym zmieniono hasło (bez wartości).</summary>
            public List<string> AccountsWithNewSecret { get; } = new();

            public bool HasChanges => ChangedFields.Count > 0;
        }

        public static Result Compute(ApiModel.Server before, ApiModel.Server after)
        {
            var result = new Result();
            if (before == null || after == null)
            {
                return result;
            }

            foreach (PropertyInfo property in typeof(ApiModel.Server)
                         .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                         .Where(p => p.CanRead && !IgnoredFields.Contains(p.Name))
                         .OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                object oldValue = property.GetValue(before);
                object newValue = property.GetValue(after);
                if (SameValue(oldValue, newValue))
                {
                    continue;
                }

                result.ChangedFields.Add(property.Name);
                result.Changes.Add(ValueFields.Contains(property.Name)
                    ? $"{property.Name}: {Format(oldValue)} → {Format(newValue)}"
                    : $"{property.Name}: changed");

                if (property.Name == nameof(ApiModel.Server.Users))
                {
                    DiffAccounts(before.Users, after.Users, result);
                }
            }

            return result;
        }

        private static void DiffAccounts(UserOptions[] before, UserOptions[] after, Result result)
        {
            var oldByName = (before ?? Array.Empty<UserOptions>()).Where(u => u?.Username != null)
                .GroupBy(u => u.Username, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var newByName = (after ?? Array.Empty<UserOptions>()).Where(u => u?.Username != null)
                .GroupBy(u => u.Username, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            result.AccountsAdded.AddRange(newByName.Keys.Where(k => !oldByName.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            result.AccountsRemoved.AddRange(oldByName.Keys.Where(k => !newByName.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            result.AccountsWithNewSecret.AddRange(newByName
                .Where(kv => oldByName.TryGetValue(kv.Key, out var old) && !string.Equals(old.Password, kv.Value.Password, StringComparison.Ordinal))
                .Select(kv => kv.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        }

        private static bool SameValue(object a, object b)
        {
            if (a == null || b == null)
            {
                return IsEmpty(a) && IsEmpty(b);
            }

            if (a is string || a.GetType().IsValueType)
            {
                return Equals(a, b);
            }

            // Tablice i rekordy: porównanie przez serializację (kolejność elementów ma znaczenie, jak w pliku ustawień).
            return JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
        }

        private static bool IsEmpty(object value) =>
            value == null || (value is string s && s.Length == 0) || (value is Array arr && arr.Length == 0);

        private static string Format(object value) => value switch
        {
            null => "(none)",
            string s when s.Length == 0 => "(none)",
            bool b => b ? "true" : "false",
            string[] list => list.Length == 0 ? "(none)" : string.Join(", ", list),
            _ => value.ToString(),
        };
    }
}
