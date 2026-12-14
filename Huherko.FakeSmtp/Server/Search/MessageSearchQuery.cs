using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using LinqKit;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Search
{
    /// <summary>
    /// Strukturalne wyszukiwanie wiadomości (etap 7, ADR-024). Parametry zapytania <c>GET /api/messages</c>;
    /// wszystkie opcjonalne, łączone przez AND. Filtr jest tłumaczony w całości na SQL i nakładany <b>po</b> zakresie
    /// ACL oraz mailboxie/folderze, więc przeszukuje wyłącznie wiadomości, które użytkownik i tak może zobaczyć.
    /// Pola tekstowe dopasowują podciąg bez rozróżniania wielkości liter (znaki <c>%</c> i <c>_</c> są zwykłymi znakami).
    /// </summary>
    public class MessageSearchQuery
    {
        /// <summary>Maksymalna długość jednego kryterium tekstowego.</summary>
        public const int MaxTermLength = 500;

        // --- Basic Search ---

        /// <summary>Podciąg nadawcy: kolumny From z listy (upstream: MAIL FROM) albo adresu z nagłówka From.</summary>
        public string From { get; set; }

        /// <summary>Podciąg kolumny To z listy (upstream: wszyscy odbiorcy z koperty tej wiadomości).</summary>
        public string To { get; set; }

        /// <summary>Podciąg tematu.</summary>
        public string Subject { get; set; }

        /// <summary>Nagłówek Message-ID, dopasowanie dokładne (nawiasy kątowe są pomijane).</summary>
        public string MessageId { get; set; }

        // --- Advanced Search ---

        /// <summary>Podciąg nagłówka Cc (nazwa lub adres).</summary>
        public string Cc { get; set; }

        /// <summary>Odebrane nie wcześniej niż (włącznie). Bez strefy czasowej = czas lokalny serwera.</summary>
        public DateTimeOffset? ReceivedFrom { get; set; }

        /// <summary>Odebrane nie później niż (włącznie). Bez strefy czasowej = czas lokalny serwera.</summary>
        public DateTimeOffset? ReceivedTo { get; set; }

        /// <summary>Adres IP klienta SMTP (dokładnie) albo podsieć CIDR (np. <c>10.0.0.0/8</c>).</summary>
        public string SourceIp { get; set; }

        /// <summary>Listener SMTP: <c>port</c> albo <c>adres:port</c> / <c>[IPv6]:port</c>.</summary>
        public string Listener { get; set; }

        /// <summary><c>true</c> = tylko z załącznikami, <c>false</c> = tylko bez załączników.</summary>
        public bool? HasAttachments { get; set; }

        /// <summary>
        /// <c>true</c> = tylko nieprzeczytane, <c>false</c> = tylko przeczytane, według indywidualnego stanu zalogowanego
        /// użytkownika (ADR-058); bez użytkownika (np. widok mailboxa) według stanu początkowego wiadomości.
        /// </summary>
        public bool? Unread { get; set; }

        /// <summary>Podciąg nadawcy z koperty SMTP (MAIL FROM).</summary>
        public string MailFrom { get; set; }

        /// <summary>Podciąg odbiorcy z koperty SMTP (RCPT TO) dostarczonego do tej kopii wiadomości.</summary>
        public string RcptTo { get; set; }

        /// <summary>Czy ustawiono jakiekolwiek kryterium.</summary>
        public bool IsEmpty =>
            IsBlank(From) && IsBlank(To) && IsBlank(Subject) && IsBlank(MessageId) && IsBlank(Cc)
            && ReceivedFrom == null && ReceivedTo == null && IsBlank(SourceIp) && IsBlank(Listener)
            && HasAttachments == null && Unread == null && IsBlank(MailFrom) && IsBlank(RcptTo);

        private static bool IsBlank(string value) => string.IsNullOrWhiteSpace(value);

        /// <summary>
        /// Waliduje kryteria i buduje predykat na <see cref="Message"/>. Przy błędach zwraca <c>false</c> i słownik
        /// <c>pole → komunikat</c> (nazwy pól jak w parametrach zapytania). Pusty obiekt daje predykat <c>null</c>.
        /// </summary>
        public bool TryBuildPredicate(out Expression<Func<Message, bool>> predicate, out IDictionary<string, string[]> errors)
            => TryBuildPredicate(null, out predicate, out errors);

        /// <summary>
        /// Jak wyżej, ale kryteria po odbiorcach koperty (<c>to</c>, <c>rcptTo</c>) dla principala bez
        /// <see cref="Huherko.FakeSmtp.Server.Acl.AccessPrincipal.CanViewAllRecipients"/> obejmują tylko widocznych
        /// odbiorców (O1, ADR-037), żeby wyszukiwanie nie zdradzało ukrytych adresatów (BCC).
        /// </summary>
        public bool TryBuildPredicate(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal, out Expression<Func<Message, bool>> predicate, out IDictionary<string, string[]> errors)
        {
            var errorList = new Dictionary<string, string[]>();
            var parts = new List<Expression<Func<Message, bool>>>();

            void Error(string field, string message) => errorList[field] = new[] { message };

            string Term(string field, string value)
            {
                if (IsBlank(value))
                {
                    return null;
                }

                string term = value.Trim();
                if (term.Length > MaxTermLength)
                {
                    Error(field, $"At most {MaxTermLength} characters.");
                    return null;
                }

                return term.ToLowerInvariant();
            }

            string from = Term("from", From);
            if (from != null)
            {
                // Kolumna From pokazywana na liście (w upstreamie to nadawca z koperty; lower() w SQLite zmienia tylko
                // ASCII) albo adres z nagłówka From (znormalizowany, małe litery także poza ASCII).
                parts.Add(m => m.From.ToLower().Contains(from) || m.HeaderFrom.Contains(from));
            }

            string to = Term("to", To);
            if (to != null)
            {
                parts.Add(principal == null || principal.CanViewAllRecipients
                    ? (Expression<Func<Message, bool>>)(m => m.To.ToLower().Contains(to))
                    : Huherko.FakeSmtp.Server.Acl.RecipientVisibility.VisibleRecipientContains(principal, to, deliveredOnly: false));
            }

            string subject = Term("subject", Subject);
            if (subject != null)
            {
                parts.Add(m => m.Subject.ToLower().Contains(subject));
            }

            if (!IsBlank(MessageId))
            {
                string messageId = MessageId.Trim().Trim('<', '>').Trim();
                if (messageId.Length == 0 || messageId.Length > 998)
                {
                    Error("messageId", "Provide the Message-ID header value (up to 998 characters).");
                }
                else
                {
                    parts.Add(m => m.MessageIdHeader == messageId);
                }
            }

            string cc = Term("cc", Cc);
            if (cc != null)
            {
                parts.Add(m => m.HeaderCc.Contains(cc));
            }

            if (ReceivedFrom != null && ReceivedTo != null && ReceivedFrom > ReceivedTo)
            {
                Error("receivedTo", "The end of the date range is earlier than its start.");
            }
            else
            {
                if (ReceivedFrom != null)
                {
                    DateTime fromUtc = ReceivedFrom.Value.UtcDateTime;
                    parts.Add(m => m.ReceivedDate >= fromUtc);
                }

                if (ReceivedTo != null)
                {
                    DateTime toUtc = ReceivedTo.Value.UtcDateTime;
                    parts.Add(m => m.ReceivedDate <= toUtc);
                }
            }

            if (!IsBlank(SourceIp))
            {
                AccessRuleType type = SourceIp.Contains('/') ? AccessRuleType.SOURCE_IP_SUBNET : AccessRuleType.SOURCE_IP;
                if (AccessRuleValueNormalizer.TryNormalize(type, SourceIp, out string ip, out string error))
                {
                    parts.Add(MessageAccessService.RulePredicate(type, ip));
                }
                else
                {
                    Error("sourceIp", type == AccessRuleType.SOURCE_IP_SUBNET ? error : "Provide an IPv4/IPv6 address or a CIDR subnet (e.g. 10.0.0.0/8).");
                }
            }

            if (!IsBlank(Listener))
            {
                if (AccessRuleValueNormalizer.TryNormalize(AccessRuleType.SMTP_LISTENER, Listener, out string listener, out string error))
                {
                    parts.Add(MessageAccessService.RulePredicate(AccessRuleType.SMTP_LISTENER, listener));
                }
                else
                {
                    Error("listener", error);
                }
            }

            if (HasAttachments == true)
            {
                parts.Add(m => m.AttachmentCount > 0);
            }
            else if (HasAttachments == false)
            {
                parts.Add(m => m.AttachmentCount == 0);
            }

            if (Unread != null)
            {
                bool wantUnread = Unread.Value;
                Guid? uid = principal?.UserId;
                if (uid == null)
                {
                    parts.Add(m => m.IsUnread == wantUnread);
                }
                else
                {
                    Guid user = uid.Value;
                    parts.Add(m => !(m.UserStates.Where(st => st.UserId == user).Select(st => st.IsRead).FirstOrDefault() ?? !m.IsUnread) == wantUnread);
                }
            }

            string mailFrom = Term("mailFrom", MailFrom);
            if (mailFrom != null)
            {
                // Koperta odtworzona z nagłówków (import) albo nieznana nie jest prawdziwym MAIL FROM.
                parts.Add(m => (m.AclDataGaps & MessageAclDataGaps.EnvelopeSender) == 0 && m.EnvelopeFrom.Contains(mailFrom));
            }

            string rcptTo = Term("rcptTo", RcptTo);
            if (rcptTo != null)
            {
                // Tylko odbiorcy dostarczeni do tej kopii (to samo, co UI pokazuje jako DeliveredTo), więc wyszukiwanie
                // nie odpowiada na pytanie o ukrytych odbiorców (np. BCC skierowane do innych mailboxów).
                if (principal == null || principal.CanViewAllRecipients)
                {
                    parts.Add(m => (m.AclDataGaps & MessageAclDataGaps.EnvelopeRecipients) == 0
                                   && m.Recipients.Any(r => r.IsDelivered && r.NormalizedAddress.Contains(rcptTo)));
                }
                else
                {
                    var visible = Huherko.FakeSmtp.Server.Acl.RecipientVisibility.VisibleRecipientContains(principal, rcptTo, deliveredOnly: true);
                    parts.Add(m => (m.AclDataGaps & MessageAclDataGaps.EnvelopeRecipients) == 0);
                    parts.Add(visible);
                }
            }

            errors = errorList;
            if (errorList.Count > 0)
            {
                predicate = null;
                return false;
            }

            predicate = parts.Count == 0 ? null : parts.Aggregate((a, b) => a.And(b));
            return true;
        }
    }
}
