using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Wpis osobnego logu odczytów wiadomości (ADR-088). Odczyty nie trafiają do głównego audit logu, bo jest ich wielokrotnie
    /// więcej niż zdarzeń administracyjnych. Tylko metadane (skrzynka, folder, nadawca z koperty, temat), nigdy treść.
    /// Brak kluczy obcych: wpis przeżywa usunięcie konta i wiadomości. Usuwa go wyłącznie retencja (<c>AuditRetentionDays</c>).
    /// </summary>
    public class MessageReadEvent
    {
        public long Id { get; set; }

        /// <summary>Czas odczytu (UTC).</summary>
        public DateTime Timestamp { get; set; }

        public Guid? ActorUserId { get; set; }

        /// <summary>Login w chwili odczytu; null dla anonimowego IMAP/POP3.</summary>
        public string ActorName { get; set; }

        /// <summary><c>Web</c>, <c>API</c>, <c>IMAP</c> albo <c>POP3</c> (eksport w tle: <c>Web</c>).</summary>
        public string Channel { get; set; }

        public string SourceIp { get; set; }

        /// <summary><c>view</c>, <c>list</c>, <c>fetch</c> albo <c>export</c>.</summary>
        public string Kind { get; set; }

        /// <summary>Administrator widział wiadomość tylko dzięki roli (poza własnym zakresem; ADR-082).</summary>
        public bool AdminOnly { get; set; }

        /// <summary>Ile wiadomości objął wpis (lista, FETCH i eksport mogą zbierać wiele).</summary>
        public int MessageCount { get; set; }

        /// <summary>Identyfikator wiadomości, gdy wpis dotyczy jednej.</summary>
        public string MessageId { get; set; }

        public string Mailbox { get; set; }

        public string Folder { get; set; }

        public DateTime? ReceivedDate { get; set; }

        /// <summary>Nadawca z koperty (jedna wiadomość).</summary>
        public string FromAddress { get; set; }

        public string Subject { get; set; }

        /// <summary>JSON: skrzynki i do 50 identyfikatorów (wiele wiadomości), <c>scopeUserId</c> eksportu.</summary>
        public string DetailsJson { get; set; }
    }
}
