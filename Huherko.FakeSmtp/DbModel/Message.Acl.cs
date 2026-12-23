using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Fields of a message prepared for the access rules. A separate file of the partial class keeps the change in
    /// Message.cs small. Addresses and domains are normalised by AclAddressNormalizer. Each copy of a message in a
    /// mailbox has its own set of these fields and its own rows of recipients.
    /// </summary>
    public partial class Message
    {
        /// <summary>
        /// Envelope sender (MAIL FROM), normalised. null for an empty sender (&lt;&gt;) or when unknown (see
        /// AclDataGaps).
        /// </summary>
        public string EnvelopeFrom { get; set; }

        /// <summary>Domain of the envelope sender (Unicode, lower case).</summary>
        public string EnvelopeFromDomain { get; set; }

        /// <summary>First address of the From header, normalised.</summary>
        public string HeaderFrom { get; set; }

        /// <summary>Domain of the From header (Unicode, lower case).</summary>
        public string HeaderFromDomain { get; set; }

        /// <summary>Value of the Message-ID header without angle brackets.</summary>
        public string MessageIdHeader { get; set; }

        /// <summary>
        /// Addresses of the Cc header for the advanced search: name &lt;address&gt;, separated by commas, in lower
        /// case. Not used by access rules.
        /// </summary>
        public string HeaderCc { get; set; }

        /// <summary>
        /// normalised addresses of the To and Cc headers in the form ,a@x,b@y, (the comma at both ends allows an exact
        /// match in SQL). Envelope addresses that are neither here nor own addresses of the user are hidden from a User
        /// without CanViewAllRecipients (Bcc). null = not computed yet (HeaderRecipientsBackfill fills it), empty text
        /// = headers without addresses or not readable.
        /// </summary>
        public string HeaderRecipients { get; set; }

        /// <summary>
        /// ADR-091: number of bytes of the <c>Bcc</c> and <c>Resent-Bcc</c> headers in <c>Data</c>, which a User without
        /// <c>CanViewAllRecipients</c> does not get. IMAP and POP3 need it to announce the exact size without reading the content.
        /// <c>null</c> = not counted yet (filled at startup by <see cref="Server.Acl.HiddenRecipientHeaders.Backfill"/>).
        /// </summary>
        public int? HiddenHeaderLength { get; set; }

        /// <summary>
        /// Remote IP address of the TCP connection as text (IPv4-mapped turned into IPv4, without a scope id).
        /// </summary>
        public string ClientAddress { get; set; }

        /// <summary>Remote IP address as 16 bytes (IPv4 as IPv4-mapped IPv6), for CIDR ranges in SQL.</summary>
        public byte[] ClientAddressBytes { get; set; }

        /// <summary>Client name from HELO/EHLO (declared by the client, not trusted).</summary>
        public string ClientName { get; set; }

        /// <summary>Local address of the SMTP listener that took the connection.</summary>
        public string LocalAddress { get; set; }

        /// <summary>Local port of the SMTP listener that took the connection.</summary>
        public int? LocalPort { get; set; }

        /// <summary>Login used in SMTP AUTH, if the session was authenticated.</summary>
        public string AuthenticatedUser { get; set; }

        /// <summary>Where the fields for the access rules come from. Pending = waits to be filled (backfill).</summary>
        public MessageAclDataSource AclDataSource { get; set; }

        /// <summary>Marked gaps in the data for access rules.</summary>
        public MessageAclDataGaps AclDataGaps { get; set; }

        /// <summary>Envelope recipients (RCPT TO) of this copy of the message.</summary>
        public List<MessageRecipient> Recipients { get; set; } = new List<MessageRecipient>();
    }
}
