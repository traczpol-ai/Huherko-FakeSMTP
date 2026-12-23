using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Envelope recipient (RCPT TO), one row for each normalised address and copy of the message. Indexes for the
    /// access rules RECIPIENT_EMAIL and recipient domain.
    /// </summary>
    public class MessageRecipient
    {
        public long Id { get; set; }

        public Guid MessageId { get; set; }

        public MessageRecipientKind Kind { get; set; } = MessageRecipientKind.EnvelopeRcpt;

        /// <summary>Address exactly as the client gave it, for display.</summary>
        public string Address { get; set; }

        /// <summary>Normalised address (lower case, domain in Unicode), key for the access rules.</summary>
        public string NormalizedAddress { get; set; }

        /// <summary>
        /// Domain of the address (Unicode, lower case). null when the address has no domain (e.g. postmaster).
        /// </summary>
        public string Domain { get; set; }

        /// <summary>
        /// Whether this recipient was matched to the mailbox of this copy of the message (Message.DeliveredTo).
        /// </summary>
        public bool IsDelivered { get; set; }
    }

    public enum MessageRecipientKind
    {
        /// <summary>Adres z koperty SMTP (RCPT TO).</summary>
        EnvelopeRcpt = 0,
    }

    /// <summary>Origin of the fields for the access rules.</summary>
    public enum MessageAclDataSource
    {
        /// <summary>Wiadomość sprzed etapu 5a, czeka na uzupełnienie przez <c>MessageAclBackfillService</c>.</summary>
        Pending = 0,

        /// <summary>Zapisane przy odbiorze przez SMTP.</summary>
        Smtp = 1,

        /// <summary>Uzupełnione z danych historycznych (kolumny tekstowe, treść, zachowana sesja).</summary>
        Backfilled = 2,

        /// <summary>Import pliku .eml przez administratora (koperta odtworzona z nagłówków).</summary>
        Imported = 3,

        /// <summary>IMAP APPEND (brak koperty SMTP).</summary>
        ImapAppend = 4,

        /// <summary>
        /// ADR-061: import pliku .eml/.msg przez użytkownika. Wiadomość nie podlega regułom ACL po odbiorcach (koperta jest
        /// odtworzona z nagłówków), widzą ją tylko wskazani użytkownicy i grupy (<see cref="MessageAccessGrant"/>) oraz administrator.
        /// </summary>
        Restricted = 5,
    }

    /// <summary>
    /// Explicit gaps in the data for access rules. A flag means that the value is missing or does not come from a real
    /// SMTP transaction, so a rule of this type must not trust it. A null value without a flag means that the value is
    /// known and empty (e.g. empty sender &lt;&gt;, no From header, session without SMTP AUTH).
    /// </summary>
    [Flags]
    public enum MessageAclDataGaps
    {
        None = 0,
        EnvelopeSender = 1,
        EnvelopeRecipients = 2,
        HeaderFrom = 4,
        ClientAddress = 8,
        ClientName = 16,
        LocalEndpoint = 32,
        AuthenticatedUser = 64,
    }
}
