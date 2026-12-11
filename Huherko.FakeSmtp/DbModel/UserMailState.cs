using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>Folder systemowy użytkownika w stylu Exchange Online (ADR-058); <see cref="Custom"/> = folder własny.</summary>
    public enum UserFolderKind
    {
        Custom = 0,
        Inbox = 1,
        Drafts = 2,
        Sent = 3,
        Deleted = 4,
        Junk = 5,
        Archive = 6,
    }

    /// <summary>
    /// Folder pocztowy jednego użytkownika (ADR-058). Struktura jest własna dla użytkownika: nie ma kopii wiadomości,
    /// a przeniesienie u jednego użytkownika nie zmienia niczego u pozostałych.
    /// </summary>
    public class UserFolder
    {
        public Guid Id { get; set; }

        public Guid UserId { get; set; }
        public AppUser User { get; set; }

        public Guid? ParentId { get; set; }
        public UserFolder Parent { get; set; }

        public string Name { get; set; }

        /// <summary>Nazwa po <see cref="NormalizeName"/>; unikalna wśród rodzeństwa (pilnuje usługa).</summary>
        public string NormalizedName { get; set; }

        public UserFolderKind Kind { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public static string NormalizeName(string name) => name?.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Indywidualny stan wiadomości jednego użytkownika (ADR-058): przeczytanie, ważność, kategorie i usunięcie z jego widoku.
    /// Brak wiersza = stan domyślny: przeczytanie z <see cref="Message.IsUnread"/> (stan sprzed ADR-058), brak flag.
    /// </summary>
    public class UserMessageState
    {
        public Guid UserId { get; set; }
        public AppUser User { get; set; }

        public Guid MessageId { get; set; }
        public Message Message { get; set; }

        /// <summary><c>null</c> = bez własnego stanu (obowiązuje stan początkowy wiadomości).</summary>
        public bool? IsRead { get; set; }

        public bool IsImportant { get; set; }

        /// <summary>Kategorie oddzielone przecinkami (bez przecinków w nazwach), do 500 znaków.</summary>
        public string Categories { get; set; }

        /// <summary>Drugie usunięcie: wiadomość znika z widoku tego użytkownika, pozostałym zostaje.</summary>
        public bool IsRemoved { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Umieszczenie wiadomości w folderze użytkownika. Brak jakiegokolwiek wiersza dla pary (użytkownik, wiadomość) oznacza
    /// folder domyślny: Elementy wysłane dla wiadomości z folderu Sent, w pozostałych przypadkach Skrzynka odbiorcza.
    /// Kopiowanie dodaje wiersz, przenoszenie zastępuje wszystkie wiersze użytkownika dla wiadomości.
    /// </summary>
    public class UserMessageFolder
    {
        public Guid UserId { get; set; }

        public Guid MessageId { get; set; }
        public Message Message { get; set; }

        public Guid FolderId { get; set; }
        public UserFolder Folder { get; set; }

        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }
}
