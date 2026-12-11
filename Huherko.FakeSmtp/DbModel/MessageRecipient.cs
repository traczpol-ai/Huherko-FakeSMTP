using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Odbiorca wiadomości z koperty SMTP (RCPT TO), jeden wiersz na znormalizowany adres i kopię wiadomości
    /// (etap 5a, ADR-007, ADR-021). Indeksy pod reguły ACL <c>RECIPIENT_EMAIL</c> i domeny odbiorcy.
    /// </summary>
    public class MessageRecipient
    {
        public long Id { get; set; }

        public Guid MessageId { get; set; }

        public MessageRecipientKind Kind { get; set; } = MessageRecipientKind.EnvelopeRcpt;

        /// <summary>Adres dokładnie tak, jak go podał klient, do wyświetlania.</summary>
        public string Address { get; set; }

        /// <summary>Adres znormalizowany (małe litery, domena w Unicode), klucz dopasowania ACL.</summary>
        public string NormalizedAddress { get; set; }

        /// <summary>Domena adresu (Unicode, małe litery). <c>null</c>, gdy adres nie ma domeny (np. <c>postmaster</c>).</summary>
        public string Domain { get; set; }

        /// <summary>Czy ten odbiorca został dopasowany do mailboxa tej kopii wiadomości (<c>Message.DeliveredTo</c>).</summary>
        public bool IsDelivered { get; set; }
    }

    public enum MessageRecipientKind
    {
        /// <summary>Adres z koperty SMTP (RCPT TO).</summary>
        EnvelopeRcpt = 0,
    }

    /// <summary>Pochodzenie pól ACL wiadomości.</summary>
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
    /// Jawne braki danych ACL. Flaga oznacza, że wartości nie ma albo nie pochodzi z rzeczywistej transakcji SMTP,
    /// więc reguła ACL tego typu nie może jej ufać. Brak flagi przy wartości <c>null</c> oznacza, że wartość
    /// jest znana i pusta (np. pusty nadawca <c>&lt;&gt;</c>, brak nagłówka From, sesja bez SMTP AUTH).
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
