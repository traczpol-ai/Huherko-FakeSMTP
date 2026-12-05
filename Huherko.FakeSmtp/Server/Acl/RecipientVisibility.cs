using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// O1 (ADR-037): widoczność odbiorców z koperty SMTP. Kopia wiadomości zna wszystkie RCPT TO transakcji, także
    /// ukrytych (BCC) i dostarczonych do innych osób. User bez uprawnienia <see cref="AccessPrincipal.CanViewAllRecipients"/>
    /// widzi z koperty tylko adresy, które i tak są w nagłówkach <c>To</c>/<c>Cc</c> treści, oraz własne adresy
    /// (reguły <c>RECIPIENT_EMAIL</c>). Dotyczy listy (<c>To</c>, <c>DeliveredTo</c>), widoku (<c>Bcc</c>,
    /// <c>DeliveredTo</c>, <c>To</c> przy błędzie MIME) i wyszukiwania (tekst, <c>to</c>, <c>rcptTo</c>, sortowanie).
    /// IMAP, POP3 i surowe źródło zwracają treść wiadomości, w której koperty nie ma; SignalR wysyła tylko nazwę mailboxa.
    /// </summary>
    public static class RecipientVisibility
    {
        /// <summary>Czy adres z koperty jest widoczny dla principala.</summary>
        public static bool IsVisible(string envelopeAddress, AccessPrincipal principal, string headerRecipients)
        {
            if (principal.CanViewAllRecipients)
            {
                return true;
            }

            string normalized = AclAddressNormalizer.Normalize(envelopeAddress?.Trim().TrimEnd('.'))?.Address;
            if (normalized == null)
            {
                return false;
            }

            return principal.OwnRecipientAddresses.Contains(normalized)
                   || (!string.IsNullOrEmpty(headerRecipients) && headerRecipients.Contains("," + normalized + ",", StringComparison.Ordinal));
        }

        /// <summary>Filtruje listę adresów koperty, zachowując kolejność.</summary>
        public static string[] Filter(IEnumerable<string> envelopeAddresses, AccessPrincipal principal, string headerRecipients)
        {
            var addresses = (envelopeAddresses ?? Array.Empty<string>()).ToArray();
            return principal.CanViewAllRecipients
                ? addresses
                : addresses.Where(a => IsVisible(a, principal, headerRecipients)).ToArray();
        }

        /// <summary>Filtruje listę adresów zapisaną jako tekst rozdzielony przecinkami (kolumny upstream).</summary>
        public static string FilterCommaList(string envelopeAddresses, AccessPrincipal principal, string headerRecipients)
        {
            if (principal.CanViewAllRecipients || string.IsNullOrEmpty(envelopeAddresses))
            {
                return envelopeAddresses;
            }

            return string.Join(", ", Filter(
                envelopeAddresses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                principal, headerRecipients));
        }

        /// <summary>Ukrywa niewidoczne adresy koperty w podsumowaniu wiadomości (lista).</summary>
        public static ApiModel.MessageSummary Apply(ApiModel.MessageSummary summary, AccessPrincipal principal, string headerRecipients)
        {
            if (summary == null || principal.CanViewAllRecipients)
            {
                return summary;
            }

            summary.To = Filter(summary.To, principal, headerRecipients);
            summary.DeliveredTo = FilterCommaList(summary.DeliveredTo, principal, headerRecipients) ?? "";
            return summary;
        }

        /// <summary>Ukrywa niewidoczne adresy koperty w widoku wiadomości.</summary>
        public static ApiModel.Message Apply(ApiModel.Message message, AccessPrincipal principal, string headerRecipients)
        {
            if (message == null || principal.CanViewAllRecipients)
            {
                return message;
            }

            message.Bcc = Filter(message.Bcc, principal, headerRecipients);
            message.DeliveredTo = Filter(message.DeliveredTo, principal, headerRecipients);
            if (message.MimeParseError != null)
            {
                // Bez poprawnego MIME pole To pochodzi z koperty (upstream), a nie z nagłówka.
                message.To = Filter(message.To, principal, headerRecipients);
            }

            return message;
        }

        /// <summary>
        /// Predykat SQL: czy wśród widocznych dla principala odbiorców koperty jest adres zawierający <paramref name="term"/>
        /// (małe litery). Dla principala widzącego wszystkich zwraca <c>null</c> (wywołujący używa starego warunku).
        /// </summary>
        public static Expression<Func<Message, bool>> VisibleRecipientContains(AccessPrincipal principal, string term, bool deliveredOnly)
        {
            if (principal.CanViewAllRecipients)
            {
                return null;
            }

            List<string> own = principal.OwnRecipientAddresses.ToList();
            if (deliveredOnly)
            {
                return m => m.Recipients.Any(r => r.IsDelivered
                    && r.NormalizedAddress.Contains(term)
                    && (own.Contains(r.NormalizedAddress)
                        || (m.HeaderRecipients != null && m.HeaderRecipients.Contains("," + r.NormalizedAddress + ","))));
            }

            return m => m.Recipients.Any(r => r.NormalizedAddress.Contains(term)
                && (own.Contains(r.NormalizedAddress)
                    || (m.HeaderRecipients != null && m.HeaderRecipients.Contains("," + r.NormalizedAddress + ","))));
        }
    }
}
