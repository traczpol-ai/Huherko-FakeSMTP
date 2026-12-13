using System;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Token API dla automatyzacji (decyzja właściciela 2026-12-03). Tylko model danych;
    /// wydawanie i uwierzytelnianie tokenem to późniejszy etap. Token działa w imieniu
    /// <see cref="User"/> i ma jego rolę, uprawnienia oraz zakres ACL.
    /// Przechowujemy wyłącznie skrót SHA-256 tokenu, nigdy sam token.
    /// </summary>
    public class ApiToken
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public virtual AppUser User { get; set; }

        [Required, MaxLength(128)]
        public string Name { get; set; }

        /// <summary>Jawny prefiks tokenu (do wyszukania i rozpoznania w UI), np. pierwsze 8 znaków.</summary>
        [Required, MaxLength(16)]
        public string TokenPrefix { get; set; }

        /// <summary>
        /// ADR-077: wskazówka dla administratora, trzy pierwsze i trzy ostatnie znaki tokenu (np. <c>fak…x9Q</c>), zapisana przy
        /// tworzeniu. Null dla tokenów sprzed ADR-077. Nie wystarcza do odtworzenia tokenu.
        /// </summary>
        [MaxLength(16)]
        public string Hint { get; set; }

        /// <summary>SHA-256 całego tokenu, hex.</summary>
        [Required, MaxLength(128)]
        public string TokenHash { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? ExpiresAt { get; set; }

        public DateTime? LastUsedAt { get; set; }

        public DateTime? RevokedAt { get; set; }
    }
}
