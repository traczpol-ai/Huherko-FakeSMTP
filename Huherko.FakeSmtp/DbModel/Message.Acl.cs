using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Pola wiadomości zdenormalizowane pod reguły ACL (etap 5a, ADR-007, ADR-021). Osobny plik częściowej klasy,
    /// aby zmiana w upstreamowym <c>Message.cs</c> ograniczała się do słowa <c>partial</c> (ADR-001).
    /// Wartości adresów i domen są znormalizowane przez <see cref="Server.Acl.AclAddressNormalizer"/>.
    /// Każda kopia wiadomości per mailbox (ADR-008) ma własny komplet tych pól i własne wiersze odbiorców.
    /// </summary>
    public partial class Message
    {
        /// <summary>Nadawca z koperty (MAIL FROM), znormalizowany. <c>null</c> dla pustego nadawcy (<c>&lt;&gt;</c>) albo gdy nieznany (patrz <see cref="AclDataGaps"/>).</summary>
        public string EnvelopeFrom { get; set; }

        /// <summary>Domena nadawcy z koperty (Unicode, małe litery).</summary>
        public string EnvelopeFromDomain { get; set; }

        /// <summary>Pierwszy adres z nagłówka <c>From</c>, znormalizowany.</summary>
        public string HeaderFrom { get; set; }

        /// <summary>Domena z nagłówka <c>From</c> (Unicode, małe litery).</summary>
        public string HeaderFromDomain { get; set; }

        /// <summary>Wartość nagłówka <c>Message-ID</c> bez nawiasów kątowych.</summary>
        public string MessageIdHeader { get; set; }

        /// <summary>
        /// Adresy z nagłówka <c>Cc</c> pod wyszukiwanie zaawansowane (etap 7, ADR-024): <c>nazwa &lt;adres&gt;</c>
        /// rozdzielone przecinkami, małymi literami. Nie jest polem ACL (żadna reguła go nie używa).
        /// </summary>
        public string HeaderCc { get; set; }

        /// <summary>
        /// O1 (ADR-037): znormalizowane adresy z nagłówków <c>To</c> i <c>Cc</c> w postaci <c>,a@x,b@y,</c> (przecinek na
        /// początku i końcu pozwala na dokładne dopasowanie w SQL). Adresy koperty, których tu nie ma i które nie są
        /// własnymi adresami użytkownika, są dla User bez uprawnienia <c>CanViewAllRecipients</c> ukryte (BCC).
        /// <c>null</c> = jeszcze nie wyliczone (uzupełnia <see cref="Server.Acl.HeaderRecipientsBackfill"/>), pusty
        /// tekst = nagłówki bez adresów albo nieczytelne.
        /// </summary>
        public string HeaderRecipients { get; set; }

        /// <summary>
        /// ADR-091: number of bytes of the <c>Bcc</c> and <c>Resent-Bcc</c> headers in <c>Data</c>, which a User without
        /// <c>CanViewAllRecipients</c> does not get. IMAP and POP3 need it to announce the exact size without reading the content.
        /// <c>null</c> = not counted yet (filled at startup by <see cref="Server.Acl.HiddenRecipientHeaders.Backfill"/>).
        /// </summary>
        public int? HiddenHeaderLength { get; set; }

        /// <summary>Zdalny adres IP połączenia TCP w postaci tekstowej (IPv4-mapped zamienione na IPv4, bez scope id).</summary>
        public string ClientAddress { get; set; }

        /// <summary>Zdalny adres IP jako 16 bajtów (IPv4 jako IPv4-mapped IPv6), pod zakresy CIDR w SQL (ADR-007).</summary>
        public byte[] ClientAddressBytes { get; set; }

        /// <summary>Nazwa klienta z HELO/EHLO (deklarowana przez klienta, niezaufana).</summary>
        public string ClientName { get; set; }

        /// <summary>Lokalny adres listenera SMTP, na który przyszło połączenie.</summary>
        public string LocalAddress { get; set; }

        /// <summary>Lokalny port listenera SMTP, na który przyszło połączenie.</summary>
        public int? LocalPort { get; set; }

        /// <summary>Login użyty w SMTP AUTH, jeśli sesja była uwierzytelniona.</summary>
        public string AuthenticatedUser { get; set; }

        /// <summary>Skąd pochodzą pola ACL. <see cref="MessageAclDataSource.Pending"/> = czeka na uzupełnienie (backfill).</summary>
        public MessageAclDataSource AclDataSource { get; set; }

        /// <summary>Jawnie oznaczone braki danych ACL.</summary>
        public MessageAclDataGaps AclDataGaps { get; set; }

        /// <summary>Odbiorcy z koperty (RCPT TO) tej kopii wiadomości.</summary>
        public List<MessageRecipient> Recipients { get; set; } = new List<MessageRecipient>();
    }
}
