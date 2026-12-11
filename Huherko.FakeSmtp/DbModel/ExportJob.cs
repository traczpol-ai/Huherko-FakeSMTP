using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>Stan zadania eksportu (ADR-064).</summary>
    public enum ExportJobStatus
    {
        Queued = 0,
        Running = 1,
        Completed = 2,
        Failed = 3,
        Cancelled = 4,
        Expired = 5,
    }

    /// <summary>
    /// Zadanie eksportu wiadomości wykonywane w tle (ADR-064). Zapis nie zawiera treści wiadomości: tylko żądanie
    /// (identyfikatory, foldery, kolumny, opcje), liczniki i metadane gotowego pliku.
    /// </summary>
    public class ExportJob
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Właściciel zadania: tylko on pobiera plik i widzi zadanie.</summary>
        public Guid UserId { get; set; }

        public AppUser User { get; set; }

        /// <summary>Użytkownik, którego zakres wiadomości jest eksportowany (równy <see cref="UserId"/> poza uprawnieniem do cudzych skrzynek).</summary>
        public Guid ScopeUserId { get; set; }

        public string Format { get; set; }

        public ExportJobStatus Status { get; set; }

        /// <summary>Żądanie w JSON (bez treści wiadomości).</summary>
        public string RequestJson { get; set; }

        public int TotalCount { get; set; }

        public int ProcessedCount { get; set; }

        public int ErrorCount { get; set; }

        /// <summary>Komunikaty o błędach i pominiętych wiadomościach (bez treści, tylko id i przyczyna), JSON.</summary>
        public string MessagesJson { get; set; }

        /// <summary>Nazwa pliku w katalogu eksportów; null, gdy brak pliku.</summary>
        public string StoredFile { get; set; }

        public string FileName { get; set; }

        public string ContentType { get; set; }

        public long FileSize { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? StartedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public DateTime? ExpiresAt { get; set; }
    }

    /// <summary>Szablon eksportu. <see cref="UserId"/> = null oznacza szablon globalny administratora.</summary>
    public class ExportTemplate
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid? UserId { get; set; }

        public AppUser User { get; set; }

        public string Name { get; set; }

        public string Format { get; set; }

        /// <summary>Kolumny, ich kolejność, opcje formatu i domyślne filtry w JSON.</summary>
        public string SettingsJson { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
