using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using MimeKit;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// Dane wiadomości, na których działają warunki reguł relay (ADR-048), w postaci znormalizowanej jak pola ACL.
    /// Wartość oznaczona w <see cref="Message.AclDataGaps"/> jako niepewna (np. adres klienta przy imporcie .eml)
    /// nie jest brana pod uwagę, więc warunek tego typu nie pasuje.
    /// </summary>
    public sealed class RelayMessageFacts
    {
        public static readonly RelayMessageFacts Empty = new RelayMessageFacts();

        /// <summary>Adresy nadawcy: z koperty i z nagłówka From (bez duplikatów).</summary>
        public IReadOnlyCollection<string> SenderAddresses { get; init; } = Array.Empty<string>();

        public IReadOnlyCollection<string> SenderDomains { get; init; } = Array.Empty<string>();

        /// <summary>Adres IP klienta SMTP jako 16 bajtów (<see cref="AclAddressNormalizer.IpToBytes"/>); <c>null</c> = nieznany.</summary>
        public byte[] ClientIp { get; init; }

        /// <summary>Nazwa z HELO/EHLO, znormalizowana jak domena; <c>null</c> = nieznana albo literał adresu.</summary>
        public string ClientName { get; init; }

        /// <summary>Nazwy serwerów z nagłówków <c>Received</c> (klauzule <c>from</c>, nazwa w nawiasie, <c>by</c>).</summary>
        public IReadOnlyCollection<string> ReceivedHosts { get; init; } = Array.Empty<string>();

        /// <summary>Adresy IP z nagłówków <c>Received</c> jako 16 bajtów.</summary>
        public IReadOnlyCollection<byte[]> ReceivedIps { get; init; } = Array.Empty<byte[]>();

        /// <summary>Dane wiadomości odebranej przez SMTP (albo zapisanej w bazie inną drogą).</summary>
        public static RelayMessageFacts FromMessage(Message message)
        {
            if (message == null)
            {
                return Empty;
            }

            var senders = new List<NormalizedAddress>();
            byte[] clientIp = null;
            string clientName = null;

            if (message.AclDataSource == MessageAclDataSource.Pending)
            {
                // Wiadomość sprzed etapu 5a (jeszcze bez pól ACL): kolumny upstream i zachowana sesja.
                senders.Add(AclAddressNormalizer.Normalize(message.From));
                clientIp = AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(message.Session?.ClientAddress));
                clientName = NormalizeHost(message.Session?.ClientName);
            }
            else
            {
                MessageAclDataGaps gaps = message.AclDataGaps;
                if (!gaps.HasFlag(MessageAclDataGaps.EnvelopeSender) && message.EnvelopeFrom != null)
                {
                    senders.Add(new NormalizedAddress(message.EnvelopeFrom, message.EnvelopeFromDomain));
                }

                if (!gaps.HasFlag(MessageAclDataGaps.HeaderFrom) && message.HeaderFrom != null)
                {
                    senders.Add(new NormalizedAddress(message.HeaderFrom, message.HeaderFromDomain));
                }

                if (!gaps.HasFlag(MessageAclDataGaps.ClientAddress))
                {
                    clientIp = message.ClientAddressBytes
                        ?? AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(message.ClientAddress));
                }

                clientName = gaps.HasFlag(MessageAclDataGaps.ClientName) ? null : NormalizeHost(message.ClientName);
            }

            ParseReceived(message.Data, out var hosts, out var ips);

            return new RelayMessageFacts
            {
                SenderAddresses = senders.Where(s => s?.Address != null).Select(s => s.Address).Distinct(StringComparer.Ordinal).ToList(),
                SenderDomains = senders.Where(s => s?.Domain != null).Select(s => s.Domain).Distinct(StringComparer.Ordinal).ToList(),
                ClientIp = clientIp,
                ClientName = clientName,
                ReceivedHosts = hosts,
                ReceivedIps = ips,
            };
        }

        /// <summary>Nowa wiadomość albo odpowiedź z panelu: znany jest tylko nadawca.</summary>
        public static RelayMessageFacts ForComposedMessage(string from)
        {
            NormalizedAddress sender = null;
            try
            {
                sender = MailboxAddress.TryParse(from ?? string.Empty, out MailboxAddress parsed)
                    ? AclAddressNormalizer.Normalize(parsed.Address)
                    : AclAddressNormalizer.Normalize(from);
            }
            catch (ParseException)
            {
                sender = AclAddressNormalizer.Normalize(from);
            }

            return new RelayMessageFacts
            {
                SenderAddresses = sender?.Address != null ? new[] { sender.Address } : Array.Empty<string>(),
                SenderDomains = sender?.Domain != null ? new[] { sender.Domain } : Array.Empty<string>(),
            };
        }

        /// <summary>Nazwa serwera znormalizowana jak domena; literały adresów i wartości nie będące nazwą = <c>null</c>.</summary>
        public static string NormalizeHost(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string value = raw.Trim();
            if (value.StartsWith('[') || IPAddress.TryParse(value, out _) || value.Length > 255)
            {
                return null;
            }

            foreach (char c in value)
            {
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '.' || c == '_'))
                {
                    return null;
                }
            }

            return AclAddressNormalizer.NormalizeDomain(value);
        }

        private const int MaxReceivedHeaders = 50;

        private static readonly Regex FromClause = new(@"(?:^|\s)from\s+(?<host>[^\s();]+)(?:\s*\((?<comment>[^()]*)\))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        private static readonly Regex ByClause = new(@"(?:^|[\s)])by\s+(?<host>[^\s();]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        private static readonly Regex ParenthesizedIp = new(@"\((?<ip>[0-9A-Fa-f:.]+)\)",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        private static readonly Regex BracketedIp = new(@"\[(?:IPv6:)?(?<ip>[0-9A-Fa-f:.]+)\]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        /// <summary>
        /// Nazwy i adresy serwerów z nagłówków <c>Received</c> (RFC 5321 4.4): <c>from nazwa (rDNS [IP])</c> i <c>by nazwa</c>.
        /// Część po ostatnim średniku (data) jest pomijana. Nagłówki może dopisać nadawca, więc są niezaufane.
        /// </summary>
        internal static void ParseReceived(byte[] data, out IReadOnlyCollection<string> hosts, out IReadOnlyCollection<byte[]> ips)
        {
            var hostSet = new HashSet<string>(StringComparer.Ordinal);
            var ipList = new List<byte[]>();
            hosts = hostSet;
            ips = ipList;

            if (data == null || data.Length == 0)
            {
                return;
            }

            HeaderList headers;
            try
            {
                using var stream = new MemoryStream(data, writable: false);
                headers = HeaderList.Load(stream);
            }
            catch (Exception e) when (e is FormatException || e is ParseException || e is IOException)
            {
                return;
            }

            foreach (Header header in headers.Where(h => h.Id == HeaderId.Received).Take(MaxReceivedHeaders))
            {
                string value = header.Value ?? string.Empty;
                int semicolon = value.LastIndexOf(';');
                if (semicolon >= 0)
                {
                    value = value.Substring(0, semicolon);
                }

                value = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

                try
                {
                    foreach (Match m in FromClause.Matches(value))
                    {
                        AddHostOrIp(m.Groups["host"].Value, hostSet, ipList);
                        if (m.Groups["comment"].Success)
                        {
                            string comment = m.Groups["comment"].Value.Trim();
                            string first = comment.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                            if (first != null && !string.Equals(first, "unknown", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(first, "HELO", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(first, "EHLO", StringComparison.OrdinalIgnoreCase))
                            {
                                AddHostOrIp(first, hostSet, ipList);
                            }
                        }
                    }

                    foreach (Match m in ByClause.Matches(value))
                    {
                        AddHostOrIp(m.Groups["host"].Value, hostSet, ipList);
                    }

                    foreach (Match m in BracketedIp.Matches(value))
                    {
                        AddIp(m.Groups["ip"].Value, ipList);
                    }

                    // qmail i podobne: „from host (HELO x) (198.51.100.20)”.
                    foreach (Match m in ParenthesizedIp.Matches(value))
                    {
                        AddIp(m.Groups["ip"].Value, ipList);
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // Złośliwie długi nagłówek: bierzemy to, co zebrano do tej pory.
                }
            }
        }

        private static void AddHostOrIp(string token, HashSet<string> hosts, List<byte[]> ips)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            string trimmed = token.Trim().TrimEnd('.');
            if (trimmed.StartsWith('['))
            {
                Match m = BracketedIp.Match(trimmed);
                if (m.Success)
                {
                    AddIp(m.Groups["ip"].Value, ips);
                }

                return;
            }

            if (IPAddress.TryParse(trimmed, out _))
            {
                AddIp(trimmed, ips);
                return;
            }

            if (trimmed.All(char.IsDigit))
            {
                return;
            }

            string host = NormalizeHost(trimmed);
            if (host != null)
            {
                hosts.Add(host);
            }
        }

        private static void AddIp(string text, List<byte[]> ips)
        {
            // Tylko pełny zapis IPv4 (a.b.c.d) albo IPv6 (z dwukropkiem); IPAddress.TryParse przyjmuje też np. „1234”.
            if (string.IsNullOrEmpty(text) || (!text.Contains(':') && text.Count(c => c == '.') != 3))
            {
                return;
            }

            byte[] bytes = AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(text));
            if (bytes != null && !ips.Any(i => i.AsSpan().SequenceEqual(bytes)))
            {
                ips.Add(bytes);
            }
        }
    }
}
