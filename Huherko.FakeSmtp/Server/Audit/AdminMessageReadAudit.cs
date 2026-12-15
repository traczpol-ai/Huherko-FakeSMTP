using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Audit
{
    /// <summary>
    /// ADR-082: audyt odczytu cudzych wiadomości przez administratora. Administrator widzi wszystkie wiadomości dzięki roli;
    /// każdy odczyt wiadomości spoza jego własnego zakresu (reguły, grupy, jawne dostępy) zostawia wpis
    /// <see cref="AuditActions.MessageAdminRead"/>. Wpis zawiera tylko metadane (skrzynka, folder, data, nadawca z koperty,
    /// temat), nigdy treść. Ograniczenie ilości wpisów: jeden wpis na administratora, wiadomość i rodzaj odczytu w oknie
    /// <see cref="Window"/> (podgląd wiadomości to kilka żądań: szczegóły, HTML, załączniki), a lista to jeden wpis zbiorczy
    /// na administratora i folder w tym samym oknie.
    /// </summary>
    public static class AdminMessageReadAudit
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

        private const int MaxTrackedKeys = 20000;
        private static readonly ConcurrentDictionary<string, DateTime> LastSeen = new(StringComparer.Ordinal);

        /// <summary>Rodzaje odczytu zapisywane w polu <c>kind</c>.</summary>
        public static class Kinds
        {
            public const string View = "view";
            public const string List = "list";
            public const string Export = "export";
        }

        /// <summary>
        /// Zapisuje odczyt, jeśli <paramref name="principal"/> jest administratorem, a któraś z wiadomości leży poza jego
        /// własnym zakresem. Każdy błąd jest połykany (audyt nie może zepsuć odczytu), a wywołujący nie dostaje żadnej
        /// informacji zwrotnej.
        /// </summary>
        /// <param name="access">Serwis zakresu wiadomości.</param>
        /// <param name="audit">Dziennik audytu.</param>
        /// <param name="principal">Principal wywołującego; dla nie-administratora nic się nie dzieje.</param>
        /// <param name="ids">Identyfikatory odczytanych wiadomości.</param>
        /// <param name="kind">Jedna z <see cref="Kinds"/>.</param>
        /// <param name="groupKey">Dla listy: klucz zbiorczy (skrzynka/folder); dla pozostałych null.</param>
        /// <param name="cancellationToken">Anulowanie.</param>
        /// <param name="actorId">Jawny aktor (zadania w tle); domyślnie z żądania HTTP.</param>
        /// <param name="actorName">Nazwa jawnego aktora.</param>
        /// <param name="channel">Jawny kanał (zadania w tle); domyślnie z żądania HTTP.</param>
        public static async Task RecordAsync(IMessageAccessService access, IAuditLog audit, AccessPrincipal principal,
            IReadOnlyCollection<Guid> ids, string kind, string groupKey = null, CancellationToken cancellationToken = default,
            Guid? actorId = null, string actorName = null, string channel = null)
        {
            if (access == null || audit == null || principal == null || !principal.IsAdministrator || principal.UserId == null
                || ids == null || ids.Count == 0)
            {
                return;
            }

            try
            {
                DateTime now = DateTime.UtcNow;
                Guid admin = principal.UserId.Value;
                bool isList = kind == Kinds.List;
                var fresh = isList
                    ? (WasSeenRecently($"{admin:N}|list|{groupKey}", now) ? new List<(Guid id, string key)>() : ids.Select(id => (id, key: $"{admin:N}|list|{groupKey}")).ToList())
                    : kind == Kinds.Export
                        ? ids.Select(id => (id, key: (string)null)).ToList() // eksport to świadoma akcja: zawsze wpis, bez okna
                        : ids.Select(id => (id, key: $"{admin:N}|{kind}|{id:N}")).Where(p => !WasSeenRecently(p.key, now)).ToList();
                if (fresh.Count == 0)
                {
                    return;
                }

                var freshIds = fresh.Select(p => p.id).ToArray();
                var foreign = await access.GetAdminOnlyMessagesAsync(principal, freshIds, cancellationToken);
                foreach (string key in fresh.Select(p => p.key).Where(k => k != null).Distinct())
                {
                    Remember(key, now);
                }

                if (foreign.Count == 0)
                {
                    return;
                }

                var entry = new AuditEntry(AuditActions.MessageAdminRead).With("kind", kind).With("count", foreign.Count);
                if (foreign.Count == 1)
                {
                    var m = foreign[0];
                    entry.Target(AuditTargets.Message, m.Id, m.Subject)
                        .With("mailbox", m.Mailbox).With("folder", m.Folder).With("receivedDate", m.ReceivedDate).With("from", m.From);
                }
                else
                {
                    entry.Target(AuditTargets.Message, null, null)
                        .With("mailboxes", foreign.Select(m => m.Mailbox).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList())
                        .With("messageIds", foreign.Take(AuditDetails.MaxListItems).Select(m => m.Id.ToString()).ToList());
                }

                if (actorId != null)
                {
                    entry.Actor(actorId, actorName);
                }

                if (channel != null)
                {
                    entry.Channel = channel;
                }

                await audit.RecordAsync(entry, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Serilog.Log.ForContext(typeof(AdminMessageReadAudit)).Error(ex, "Recording the administrator read audit failed.");
            }
        }

        private static bool WasSeenRecently(string key, DateTime now) =>
            LastSeen.TryGetValue(key, out DateTime last) && now - last < Window && now >= last;

        private static void Remember(string key, DateTime now)
        {
            if (LastSeen.Count > MaxTrackedKeys)
            {
                foreach (var stale in LastSeen.Where(p => now - p.Value >= Window).Select(p => p.Key).ToList())
                {
                    LastSeen.TryRemove(stale, out _);
                }
            }

            LastSeen[key] = now;
        }

        /// <summary>Tylko do testów: czyści pamięć okna ograniczania wpisów.</summary>
        internal static void ResetForTests() => LastSeen.Clear();
    }
}
