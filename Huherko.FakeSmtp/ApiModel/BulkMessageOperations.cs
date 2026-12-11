using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.ApiModel
{
    /// <summary>
    /// ADR-049: operacja na wielu zaznaczonych wiadomościach (pomysł z upstream smtp4dev PR #2114, własna implementacja).
    /// Każdy identyfikator jest sprawdzany osobno w zakresie ACL użytkownika; wiadomość spoza zakresu
    /// wygląda tak samo jak nieistniejąca (ADR-005).
    /// </summary>
    public class BulkMessageRequest
    {
        /// <summary>Największa liczba wiadomości w jednym żądaniu.</summary>
        public const int MaxIds = 500;

        public Guid[] Ids { get; set; }
    }

    public class BulkRelayRequest : BulkMessageRequest
    {
        /// <summary>Puste = pierwotni odbiorcy każdej wiadomości (jak w POST /api/messages/{id}/relay).</summary>
        public string[] OverrideRecipientAddresses { get; set; }
    }

    /// <summary>Oznaczanie wskazanych wiadomości jako przeczytane (<c>read</c> = true, domyślnie) albo nieprzeczytane.</summary>
    public class BulkMarkReadRequest : BulkMessageRequest
    {
        public bool? Read { get; set; }
    }

    public class BulkMarkReadResult
    {
        public List<Guid> Updated { get; set; } = new();

        /// <summary>Nie istnieją albo są poza zakresem użytkownika (nie zostały zmienione).</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    /// <summary>ADR-058: przeniesienie albo kopiowanie wiadomości do folderu użytkownika.</summary>
    public class BulkMoveRequest : BulkMessageRequest
    {
        public Guid FolderId { get; set; }
    }

    public class BulkMailResult
    {
        public List<Guid> Updated { get; set; } = new();

        /// <summary>Usunięte z indywidualnego widoku (drugie usunięcie z Elementów usuniętych).</summary>
        public List<Guid> Removed { get; set; } = new();

        /// <summary>Nie istnieją albo są poza zakresem użytkownika.</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    public class BulkDeleteResult
    {
        public List<Guid> Deleted { get; set; } = new();

        /// <summary>Nie istnieją albo są poza zakresem użytkownika.</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    public static class BulkRelayStatus
    {
        public const string Relayed = "relayed";
        public const string Blocked = "blocked";
        public const string Failed = "failed";
        public const string NotFound = "notFound";
    }

    public class BulkRelayItemResult
    {
        public Guid Id { get; set; }

        /// <summary>Jedna z wartości <see cref="BulkRelayStatus"/>.</summary>
        public string Status { get; set; }

        public string Detail { get; set; }
    }

    public class BulkRelayResult
    {
        public List<BulkRelayItemResult> Results { get; set; } = new();
    }
}
