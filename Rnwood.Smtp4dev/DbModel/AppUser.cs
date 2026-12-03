using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Rnwood.Smtp4dev.DbModel
{
    /// <summary>
    /// Użytkownik aplikacji przechowywany w bazie (ADR-002). Hasło wyłącznie jako hash
    /// (<see cref="Rnwood.Smtp4dev.Server.Identity.IAppPasswordHasher"/>), nigdy plaintext.
    /// </summary>
    public class AppUser
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required, MaxLength(256)]
        public string UserName { get; set; }

        /// <summary>Login po <see cref="NormalizeUserName"/>; unikalny indeks.</summary>
        [Required, MaxLength(256)]
        public string NormalizedUserName { get; set; }

        [MaxLength(256)]
        public string DisplayName { get; set; }

        /// <summary>Hash w formacie ASP.NET Core Identity v3 (PBKDF2). Null = brak hasła, logowanie niemożliwe.</summary>
        [MaxLength(512)]
        public string PasswordHash { get; set; }

        public int RoleId { get; set; } = Role.UserId;

        public virtual Role Role { get; set; }

        public bool IsEnabled { get; set; } = true;

        public bool MustChangePassword { get; set; }

        /// <summary>Zmieniany przy każdej zmianie hasła/uprawnień; unieważnia sesje (etap 3c).</summary>
        [Required, MaxLength(64)]
        public string SecurityStamp { get; set; } = NewSecurityStamp();

        /// <summary>
        /// Uprawnienie nadawane przez administratora: oznaczanie wiadomości w zakresie użytkownika
        /// jako przeczytane/nieprzeczytane. Domyślnie wyłączone (decyzja właściciela 2026-12-03).
        /// </summary>
        public bool CanMarkMessagesRead { get; set; }

        /// <summary>
        /// Uprawnienie nadawane przez administratora: usuwanie wiadomości w zakresie użytkownika.
        /// Domyślnie wyłączone (decyzja właściciela 2026-12-03).
        /// </summary>
        public bool CanDeleteMessages { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public DateTime? LastLoginAt { get; set; }

        public int FailedLoginCount { get; set; }

        public DateTime? LockoutEnd { get; set; }

        public virtual ICollection<ApiToken> ApiTokens { get; set; } = new List<ApiToken>();

        public bool IsAdministrator => RoleId == Role.AdministratorId;

        public static string NormalizeUserName(string userName)
        {
            return userName?.Trim().ToUpperInvariant();
        }

        public static string NewSecurityStamp()
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
