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
    /// ADR-082 i ADR-088: audyt odczytu wiadomości. Każdy odczyt wiadomości przez dowolne konto (User, Administrator, token API,
    /// IMAP, POP3, eksport, pobranie .eml/.msg, załączniki, podgląd w UI) zostawia wpis metadanych (skrzynka, folder, data,
    /// nadawca z koperty, temat), nigdy treści. Administrator czytający wiadomość spoza własnego zakresu (widoczną tylko dzięki
    /// roli) zostawia wpis <see cref="AuditActions.MessageAdminRead"/>; wszystkie pozostałe odczyty to
    /// <see cref="AuditActions.MessageRead"/>. Ograniczenie ilości wpisów: jeden wpis na konto, wiadomość i rodzaj odczytu w oknie
    /// <see cref="Window"/> (podgląd to kilka żądań), lista to jeden wpis zbiorczy na konto i folder w tym samym oknie,
    /// a jedno wywołanie z wieloma wiadomościami (FETCH, eksport) to jeden wpis zbiorczy.
    /// </summary>
    public static class MessageReadAudit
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

            /// <summary>Pobranie przez IMAP (FETCH) albo POP3 (RETR/TOP).</summary>
            public const string Fetch = "fetch";
        }

        /// <summary>
        /// Zapisuje odczyt. Każdy błąd jest połykany (audyt nie może zepsuć odczytu), a wywołujący nie dostaje żadnej
        /// informacji zwrotnej. Anonimowy IMAP/POP3 (bez konta) też zostawia wpis, bez aktora.
        /// </summary>
        /// <param name="access">Serwis zakresu wiadomości.</param>
        /// <param name="audit">Dziennik audytu.</param>
        /// <param name="principal">Principal wywołującego; null = anonimowy widok IMAP/POP3.</param>
        /// <param name="ids">Identyfikatory odczytanych wiadomości.</param>
        /// <param name="kind">Jedna z <see cref="Kinds"/>.</param>
        /// <param name="groupKey">Dla listy: klucz zbiorczy (skrzynka/folder); dla pozostałych null.</param>
        /// <param name="cancellationToken">Anulowanie.</param>
        /// <param name="actorId">Jawny aktor (zadania w tle, IMAP, POP3); domyślnie z żądania HTTP.</param>
        /// <param name="actorName">Nazwa jawnego aktora.</param>
        /// <param name="channel">Jawny kanał (zadania w tle, IMAP, POP3); domyślnie z żądania HTTP.</param>
        /// <param name="sourceIp">Jawny adres klienta (IMAP, POP3).</param>
        /// <param name="scopeUserId">Eksport w zakresie innego konta: jego identyfikator trafia do szczegółów.</param>
        public static async Task RecordAsync(IMessageAccessService access, IAuditLog audit, AccessPrincipal principal,
            IReadOnlyCollection<Guid> ids, string kind, string groupKey = null, CancellationToken cancellationToken = default,
            Guid? actorId = null, string actorName = null, string channel = null, string sourceIp = null, Guid? scopeUserId = null)
        {
            if (access == null || audit == null || ids == null || ids.Count == 0)
            {
                return;
            }

            try
            {
                DateTime now = DateTime.UtcNow;
                string who = (actorId ?? principal?.UserId)?.ToString("N") ?? "anonymous|" + channel;
                bool isList = kind == Kinds.List;
                var fresh = isList
                    ? (WasSeenRecently($"{who}|list|{groupKey}", now) ? new List<(Guid id, string key)>() : ids.Select(id => (id, key: $"{who}|list|{groupKey}")).ToList())
                    : kind == Kinds.Export
                        ? ids.Select(id => (id, key: (string)null)).ToList() // eksport to świadoma akcja: zawsze wpis, bez okna
                        : ids.Select(id => (id, key: $"{who}|{kind}|{id:N}")).Where(p => !WasSeenRecently(p.key, now)).ToList();
                if (fresh.Count == 0)
                {
                    return;
                }

                var freshIds = fresh.Select(p => p.id).ToArray();
                var infos = await access.GetReadAuditInfoAsync(principal, freshIds, cancellationToken);
                foreach (string key in fresh.Select(p => p.key).Where(k => k != null).Distinct())
                {
                    Remember(key, now);
                }

                foreach (bool adminOnly in new[] { true, false })
                {
                    var group = infos.Where(i => i.AdminOnly == adminOnly).Select(i => i.Info).ToList();
                    if (group.Count == 0)
                    {
                        continue;
                    }

                    var entry = new AuditEntry(adminOnly ? AuditActions.MessageAdminRead : AuditActions.MessageRead)
                        .With("kind", kind).With("count", group.Count);
                    if (scopeUserId != null)
                    {
                        entry.With("scopeUserId", scopeUserId.Value.ToString());
                    }

                    if (group.Count == 1)
                    {
                        var m = group[0];
                        entry.Target(AuditTargets.Message, m.Id, m.Subject)
                            .With("mailbox", m.Mailbox).With("folder", m.Folder).With("receivedDate", m.ReceivedDate).With("from", m.From);
                    }
                    else
                    {
                        entry.Target(AuditTargets.Message, null, null)
                            .With("mailboxes", group.Select(m => m.Mailbox).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList())
                            .With("messageIds", group.Take(AuditDetails.MaxListItems).Select(m => m.Id.ToString()).ToList());
                    }

                    if (actorId != null || channel != null || sourceIp != null)
                    {
                        if (actorId != null)
                        {
                            entry.Actor(actorId, actorName);
                        }

                        if (channel != null)
                        {
                            entry.Channel = channel;
                        }

                        if (sourceIp != null)
                        {
                            entry.SourceIp = sourceIp;
                        }
                    }

                    await audit.RecordAsync(entry, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Serilog.Log.ForContext(typeof(MessageReadAudit)).Error(ex, "Recording the message read audit failed.");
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
