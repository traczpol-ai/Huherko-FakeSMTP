using System;
using System.ComponentModel.DataAnnotations;

namespace Rnwood.Smtp4dev.DbModel
{
    /// <summary>
    /// Sesja panelu Web po stronie serwera (O8, ADR-038). Cookie niesie identyfikator sesji (claim
    /// <c>smtp4dev:sid</c>); cookie bez ważnego wiersza jest odrzucane, więc wylogowanie unieważnia także skopiowane
    /// cookie, a nie tylko usuwa je z przeglądarki.
    /// </summary>
    public class WebSession
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public virtual AppUser User { get; set; }

        public DateTime CreatedAt { get; set; }

        /// <summary>Ostatnie użycie (zapisywane najwyżej raz na minutę); bezczynność dłuższa niż ważność cookie = koniec.</summary>
        public DateTime LastSeenAt { get; set; }

        /// <summary>Wylogowanie albo unieważnienie; wiersz jest usuwany przy najbliższym sprzątaniu.</summary>
        public DateTime? RevokedAt { get; set; }

        [MaxLength(45)]
        public string ClientAddress { get; set; }
    }
}
