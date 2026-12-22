using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using MimeKit;
using MimeKit.Utils;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// Dane wejściowe do wyliczenia pól ACL wiadomości. Flagi <c>*Known</c> mówią, czy dane źródło w ogóle istnieje;
    /// gdy nie istnieje, odpowiednie pola zostają puste, a brak trafia do <see cref="Message.AclDataGaps"/>.
    /// </summary>
    public sealed class MessageAclInput
    {
        public MessageAclDataSource Source { get; init; }

        public byte[] Data { get; init; }

        public bool EnvelopeKnown { get; init; }
        public string EnvelopeFrom { get; init; }
        public IReadOnlyCollection<string> EnvelopeRecipients { get; init; } = Array.Empty<string>();
        public IReadOnlyCollection<string> DeliveredTo { get; init; } = Array.Empty<string>();

        /// <summary>Koperta nie pochodzi z rzeczywistej transakcji SMTP (np. import), więc jest oznaczona jako brak.</summary>
        public bool EnvelopeUntrusted { get; init; }

        public bool ConnectionKnown { get; init; }
        public IPAddress ClientAddress { get; init; }
        public string ClientName { get; init; }

        public bool LocalEndpointKnown { get; init; }
        public IPEndPoint LocalEndPoint { get; init; }

        public bool AuthenticationKnown { get; init; }
        public string AuthenticatedUser { get; init; }

        /// <summary>
        /// Dane z wiadomości biblioteki SMTP: koperta z MAIL FROM/RCPT TO, IP i HELO z sesji, lokalny endpoint
        /// listenera i login SMTP AUTH. Dla źródła innego niż <see cref="MessageAclDataSource.Smtp"/> (import)
        /// koperta jest oznaczana jako niewiarygodna.
        /// </summary>
        public static MessageAclInput FromSmtpMessage(
            Rnwood.SmtpServer.IMessage message,
            IReadOnlyCollection<string> deliveredTo,
            byte[] data,
            MessageAclDataSource source)
        {
            Rnwood.SmtpServer.ISession session = message.Session;
            string authenticatedUser = null;
            if (session?.Authenticated == true
                && session.AuthenticationCredentials is Rnwood.SmtpServer.Extensions.Auth.IAuthenticationCredentialsCanValidateWithPassword credentials)
            {
                authenticatedUser = credentials.Username;
            }

            return new MessageAclInput
            {
                Source = source,
                Data = data,
                EnvelopeKnown = true,
                EnvelopeFrom = message.From,
                EnvelopeRecipients = message.Recipients?.ToArray() ?? Array.Empty<string>(),
                DeliveredTo = deliveredTo ?? Array.Empty<string>(),
                EnvelopeUntrusted = source != MessageAclDataSource.Smtp,
                ConnectionKnown = session != null,
                ClientAddress = session?.ClientAddress,
                ClientName = session?.ClientName,
                LocalEndpointKnown = session?.LocalEndPoint != null,
                LocalEndPoint = session?.LocalEndPoint,
                AuthenticationKnown = session != null,
                AuthenticatedUser = authenticatedUser,
            };
        }
    }

    /// <summary>
    /// Wylicza zdenormalizowane pola ACL na <see cref="Message"/> i wiersze <see cref="MessageRecipient"/>
    /// (etap 5a, ADR-021). Ta sama ścieżka dla SMTP, importu, IMAP APPEND i backfillu.
    /// </summary>
    public static class MessageAclDataBuilder
    {
        private const int MaxMessageIdLength = 998;

        /// <summary>Limit długości <see cref="Message.HeaderCc"/> (etap 7).</summary>
        public const int MaxHeaderCcLength = 4000;

        public static void Populate(Message message, MessageAclInput input)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(input);

            MessageAclDataGaps gaps = MessageAclDataGaps.None;

            // Koperta
            message.Recipients ??= new List<MessageRecipient>();
            message.Recipients.Clear();
            if (input.EnvelopeKnown)
            {
                NormalizedAddress from = AclAddressNormalizer.Normalize(input.EnvelopeFrom);
                message.EnvelopeFrom = from?.Address;
                message.EnvelopeFromDomain = from?.Domain;

                foreach (MessageRecipient recipient in BuildRecipients(input.EnvelopeRecipients, input.DeliveredTo))
                {
                    message.Recipients.Add(recipient);
                }

                if (input.EnvelopeUntrusted)
                {
                    gaps |= MessageAclDataGaps.EnvelopeSender | MessageAclDataGaps.EnvelopeRecipients;
                }
            }
            else
            {
                message.EnvelopeFrom = null;
                message.EnvelopeFromDomain = null;
                gaps |= MessageAclDataGaps.EnvelopeSender | MessageAclDataGaps.EnvelopeRecipients;
            }

            message.HiddenHeaderLength = HiddenRecipientHeaders.Length(input.Data);

            // Nagłówki
            if (TryReadHeaders(input.Data, out HeaderList headers))
            {
                NormalizedAddress headerFrom = ExtractHeaderFrom(headers, out bool fromUnparseable);
                message.HeaderFrom = headerFrom?.Address;
                message.HeaderFromDomain = headerFrom?.Domain;
                if (fromUnparseable)
                {
                    gaps |= MessageAclDataGaps.HeaderFrom;
                }

                message.MessageIdHeader = ExtractMessageId(headers);
                message.HeaderCc = ExtractCc(headers);
                message.HeaderRecipients = ExtractHeaderRecipients(headers);
            }
            else
            {
                message.HeaderFrom = null;
                message.HeaderFromDomain = null;
                message.MessageIdHeader = null;
                message.HeaderCc = null;
                message.HeaderRecipients = string.Empty;
                gaps |= MessageAclDataGaps.HeaderFrom;
            }

            // Połączenie TCP
            if (input.ConnectionKnown && input.ClientAddress != null)
            {
                message.ClientAddress = AclAddressNormalizer.NormalizeIp(input.ClientAddress);
                message.ClientAddressBytes = AclAddressNormalizer.IpToBytes(input.ClientAddress);
            }
            else
            {
                message.ClientAddress = null;
                message.ClientAddressBytes = null;
                gaps |= MessageAclDataGaps.ClientAddress;
            }

            if (input.ConnectionKnown)
            {
                message.ClientName = string.IsNullOrWhiteSpace(input.ClientName) ? null : Truncate(input.ClientName.Trim(), 255);
            }
            else
            {
                message.ClientName = null;
                gaps |= MessageAclDataGaps.ClientName;
            }

            if (input.LocalEndpointKnown && input.LocalEndPoint != null)
            {
                message.LocalAddress = AclAddressNormalizer.NormalizeIp(input.LocalEndPoint.Address);
                message.LocalPort = input.LocalEndPoint.Port;
            }
            else
            {
                message.LocalAddress = null;
                message.LocalPort = null;
                gaps |= MessageAclDataGaps.LocalEndpoint;
            }

            if (input.AuthenticationKnown)
            {
                message.AuthenticatedUser = string.IsNullOrWhiteSpace(input.AuthenticatedUser) ? null : Truncate(input.AuthenticatedUser.Trim(), 255);
            }
            else
            {
                message.AuthenticatedUser = null;
                gaps |= MessageAclDataGaps.AuthenticatedUser;
            }

            message.AclDataSource = input.Source;
            message.AclDataGaps = gaps;
        }

        /// <summary>Kopiuje pola ACL i odbiorców na kopię wiadomości (IMAP COPY), bez wspólnych encji.</summary>
        public static void CopyTo(Message source, Message target)
        {
            target.EnvelopeFrom = source.EnvelopeFrom;
            target.EnvelopeFromDomain = source.EnvelopeFromDomain;
            target.HeaderFrom = source.HeaderFrom;
            target.HeaderFromDomain = source.HeaderFromDomain;
            target.MessageIdHeader = source.MessageIdHeader;
            target.HeaderCc = source.HeaderCc;
            target.HeaderRecipients = source.HeaderRecipients;
            target.HiddenHeaderLength = source.HiddenHeaderLength;
            target.ClientAddress = source.ClientAddress;
            target.ClientAddressBytes = source.ClientAddressBytes?.ToArray();
            target.ClientName = source.ClientName;
            target.LocalAddress = source.LocalAddress;
            target.LocalPort = source.LocalPort;
            target.AuthenticatedUser = source.AuthenticatedUser;
            target.AclDataSource = source.AclDataSource;
            target.AclDataGaps = source.AclDataGaps;
            target.Recipients = (source.Recipients ?? new List<MessageRecipient>())
                .Select(r => new MessageRecipient
                {
                    Kind = r.Kind,
                    Address = r.Address,
                    NormalizedAddress = r.NormalizedAddress,
                    Domain = r.Domain,
                    IsDelivered = r.IsDelivered,
                })
                .ToList();
        }

        /// <summary>Dzieli listę adresów zapisaną przez upstream jako tekst „a, b” (<c>Message.To</c>/<c>DeliveredTo</c>).</summary>
        public static IReadOnlyCollection<string> SplitLegacyAddressList(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Array.Empty<string>();
            }

            return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        private static IEnumerable<MessageRecipient> BuildRecipients(IEnumerable<string> recipients, IEnumerable<string> deliveredTo)
        {
            var delivered = new HashSet<string>(
                (deliveredTo ?? Enumerable.Empty<string>())
                    .Select(d => AclAddressNormalizer.Normalize(d)?.Address)
                    .Where(a => a != null),
                StringComparer.Ordinal);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in recipients ?? Enumerable.Empty<string>())
            {
                NormalizedAddress normalized = AclAddressNormalizer.Normalize(raw);
                if (normalized == null || !seen.Add(normalized.Address))
                {
                    continue;
                }

                yield return new MessageRecipient
                {
                    Kind = MessageRecipientKind.EnvelopeRcpt,
                    // Bez upstreamowego PunyCodeReplacer: jego wzorzec kończy etykietę na '-' i psuje np. xn--bcher-kva.
                    Address = Truncate(raw.Trim(), AclAddressNormalizer.MaxLength),
                    NormalizedAddress = normalized.Address,
                    Domain = normalized.Domain,
                    IsDelivered = delivered.Contains(normalized.Address),
                };
            }
        }

        private static bool TryReadHeaders(byte[] data, out HeaderList headers)
        {
            headers = null;
            if (data == null || data.Length == 0)
            {
                return false;
            }

            try
            {
                using var stream = new MemoryStream(data, writable: false);
                var parser = new MimeParser(stream, MimeFormat.Entity);
                headers = parser.ParseHeaders();
                return headers.Count > 0;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static NormalizedAddress ExtractHeaderFrom(HeaderList headers, out bool unparseable)
        {
            unparseable = false;
            int index = headers.IndexOf(HeaderId.From);
            if (index < 0)
            {
                return null;
            }

            Header header = headers[index];
            if (!InternetAddressList.TryParse(ParserOptions.Default, header.RawValue, out InternetAddressList list))
            {
                unparseable = true;
                return null;
            }

            MailboxAddress first = list.Mailboxes.FirstOrDefault();
            NormalizedAddress normalized = first == null ? null : AclAddressNormalizer.Normalize(first.Address);
            if (normalized == null)
            {
                unparseable = true;
            }

            return normalized;
        }

        private static string ExtractMessageId(HeaderList headers)
        {
            string raw = headers[HeaderId.MessageId];
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string id = MimeUtils.EnumerateReferences(raw).FirstOrDefault();
            if (string.IsNullOrEmpty(id))
            {
                id = raw.Trim().Trim('<', '>').Trim();
            }

            return id.Length == 0 ? null : Truncate(id, MaxMessageIdLength);
        }

        /// <summary>
        /// Nagłówki <c>Cc</c> jako tekst do wyszukiwania (etap 7): <c>nazwa &lt;adres&gt;</c>, adres znormalizowany
        /// (domena w Unicode), całość małymi literami. Nagłówek, którego nie da się sparsować, jest zapisywany surowo.
        /// </summary>
        internal static string ExtractCc(HeaderList headers)
        {
            var parts = new List<string>();
            foreach (Header header in headers.Where(h => h.Id == HeaderId.Cc))
            {
                if (InternetAddressList.TryParse(ParserOptions.Default, header.RawValue, out InternetAddressList list))
                {
                    foreach (MailboxAddress mailbox in list.Mailboxes)
                    {
                        string address = AclAddressNormalizer.Normalize(mailbox.Address)?.Address ?? mailbox.Address;
                        parts.Add(string.IsNullOrWhiteSpace(mailbox.Name) ? $"<{address}>" : $"{mailbox.Name.Trim()} <{address}>");
                    }
                }
                else if (!string.IsNullOrWhiteSpace(header.Value))
                {
                    parts.Add(header.Value.Trim());
                }
            }

            if (parts.Count == 0)
            {
                return null;
            }

            return Truncate(string.Join(", ", parts).ToLowerInvariant(), MaxHeaderCcLength);
        }

        /// <summary>
        /// O1 (ADR-037): adresy z nagłówków <c>To</c> i <c>Cc</c> po <see cref="AclAddressNormalizer"/>, w postaci
        /// <c>,a@x,b@y,</c>. Nagłówek, którego nie da się sparsować, nie dodaje adresów (bezpieczniej ukryć niż ujawnić).
        /// </summary>
        public static string ExtractHeaderRecipients(HeaderList headers)
        {
            var addresses = new List<string>();
            foreach (Header header in headers.Where(h => h.Id == HeaderId.To || h.Id == HeaderId.Cc))
            {
                if (InternetAddressList.TryParse(ParserOptions.Default, header.RawValue, out InternetAddressList list))
                {
                    foreach (MailboxAddress mailbox in list.Mailboxes)
                    {
                        string address = AclAddressNormalizer.Normalize(mailbox.Address)?.Address;
                        if (address != null && !addresses.Contains(address))
                        {
                            addresses.Add(address);
                        }
                    }
                }
            }

            return FormatAddressSet(addresses);
        }

        /// <summary>Wylicza <see cref="Message.HeaderRecipients"/> z surowej treści (backfill).</summary>
        public static string ExtractHeaderRecipients(byte[] data) =>
            TryReadHeaders(data, out HeaderList headers) ? ExtractHeaderRecipients(headers) : string.Empty;

        /// <summary>Zbiór adresów jako <c>,a,b,</c>; pusty zbiór = pusty tekst.</summary>
        public static string FormatAddressSet(IEnumerable<string> addresses)
        {
            var list = addresses.Where(a => !string.IsNullOrEmpty(a)).ToList();
            return list.Count == 0 ? string.Empty : "," + string.Join(",", list) + ",";
        }

        private static string Truncate(string value, int max) => value.Length <= max ? value : value.Substring(0, max);
    }
}
