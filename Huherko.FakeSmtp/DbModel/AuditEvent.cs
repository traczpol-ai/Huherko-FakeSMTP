using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Wpis audit logu (etap 14, ADR-013, ADR-033). Tabela jest append-only: triggery SQLite blokują UPDATE zawsze
    /// i DELETE poza przebiegiem retencji audytu (bramka <c>AuditPurgeGate</c>). Nie ma kluczy obcych do użytkowników,
    /// więc wpis zostaje po usunięciu konta (nazwa aktora i celu jest zapisana w chwili zdarzenia).
    /// Szczegóły (<see cref="DetailsJson"/>) powstają wyłącznie przez <c>AuditDetails</c>, które odrzuca klucze
    /// wyglądające na sekrety; haseł, tokenów i wartości sekretnych ustawień nie zapisujemy nigdy.
    /// </summary>
    public class AuditEvent
    {
        public long Id { get; set; }

        /// <summary>Czas zdarzenia (UTC).</summary>
        public DateTime Timestamp { get; set; }

        /// <summary>Kategoria = pierwszy człon <see cref="Action"/>, np. <c>auth</c>, <c>user</c>, <c>acl</c>.</summary>
        public string Category { get; set; }

        /// <summary>Stała z <c>AuditActions</c>, np. <c>auth.login.failed</c>.</summary>
        public string Action { get; set; }

        /// <summary><c>Success</c>, <c>Failure</c> albo <c>Denied</c>.</summary>
        public string Outcome { get; set; }

        public Guid? ActorUserId { get; set; }

        /// <summary>Login aktora w chwili zdarzenia, <c>system</c> dla procesów wewnętrznych, null dla nieznanego.</summary>
        public string ActorName { get; set; }

        /// <summary><c>Web</c>, <c>IMAP</c>, <c>POP3</c>, <c>CLI</c> albo <c>System</c>.</summary>
        public string Channel { get; set; }

        public string SourceIp { get; set; }

        /// <summary>Np. <c>User</c>, <c>Listener</c>, <c>Settings</c>, <c>Message</c>, <c>Mailbox</c>.</summary>
        public string TargetType { get; set; }

        public string TargetId { get; set; }

        public string TargetName { get; set; }

        /// <summary>Obiekt JSON z białej listy pól (<c>AuditDetails</c>), null gdy brak.</summary>
        public string DetailsJson { get; set; }
    }
}
