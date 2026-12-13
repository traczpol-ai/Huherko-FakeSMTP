using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Użytkownik aplikacji przechowywany w bazie (ADR-002). Hasło wyłącznie jako hash
    /// (<see cref="Huherko.FakeSmtp.Server.Identity.IAppPasswordHasher"/>), nigdy plaintext.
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

        /// <summary>
        /// ADR-076: administrator wymaga passkey (WebAuthn) jako drugiego składnika przy logowaniu hasłem do panelu Web.
        /// Dotyczy tylko kont lokalnych z rolą User; dla administratora flaga jest ignorowana (<see cref="PasskeyEnforced"/>).
        /// </summary>
        public bool PasskeyRequired { get; set; }

        /// <summary>ADR-078: globalne wymaganie passkey włączone (nie jest zapisywane; wczytywane razem z kontem).</summary>
        [NotMapped]
        public bool GlobalPasskeyRequired { get; set; }

        /// <summary>Faktyczne wymaganie passkey: flaga konta albo globalna, konto lokalne (ma hasło) i nie administrator.</summary>
        [NotMapped]
        public bool PasskeyEnforced => (PasskeyRequired || GlobalPasskeyRequired) && !IsAdministrator && !string.IsNullOrEmpty(PasswordHash);

        /// <summary>Liczba zarejestrowanych passkeys (nie jest zapisywana; wczytywana przez <c>PasskeyService</c>).</summary>
        [NotMapped]
        public int PasskeyCount { get; set; }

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

        /// <summary>
        /// Uprawnienie nadawane przez administratora (O1, ADR-037): widoczność wszystkich odbiorców z koperty SMTP
        /// (w tym BCC i adresatów dostarczonych do innych osób) w liście, widoku i wyszukiwaniu. Domyślnie wyłączone:
        /// User widzi tylko adresy z nagłówków To/Cc i własne adresy z reguł <c>RECIPIENT_EMAIL</c>.
        /// </summary>
        public bool CanViewAllRecipients { get; set; }

        /// <summary>
        /// ADR-079: skrzynka (nazwa z Settings &gt; Mailboxes), do której trafia poczta wysłana po SMTP AUTH tym kontem, gdy włączone
        /// jest "Deliver messages to sending user's default mailbox". Null lub "Default" = skrzynka domyślna.
        /// Zastępuje pole DefaultMailbox starej listy <c>ServerOptions.Users</c>.
        /// </summary>
        [MaxLength(256)]
        public string DefaultMailbox { get; set; }

        /// <summary>
        /// ADR-064: formaty eksportu (flagi <c>ExportFormats</c>) nadane na koncie. Domyślnie EML i MSG, jak przed wprowadzeniem
        /// uprawnień eksportu, więc dotychczasowe pobieranie nadal działa.
        /// </summary>
        public int ExportFormats { get; set; } = 3;

        /// <summary>
        /// ADR-053: uprawnienia z grup użytkownika (nie jest zapisywane w bazie; wczytywane razem z kontem przez
        /// <see cref="Huherko.FakeSmtp.Server.Identity.UserGroupPermissions"/>).
        /// </summary>
        [NotMapped]
        public GroupGrants GroupGrants { get; set; }

        /// <summary>Uprawnienie efektywne: konto albo dowolna włączona grupa.</summary>
        public bool EffectiveCanMarkMessagesRead => CanMarkMessagesRead || GroupGrants.CanMarkMessagesRead;

        public bool EffectiveCanDeleteMessages => CanDeleteMessages || GroupGrants.CanDeleteMessages;

        public bool EffectiveCanViewAllRecipients => CanViewAllRecipients || GroupGrants.CanViewAllRecipients;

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

    /// <summary>Uprawnienia nadane użytkownikowi przez jego (włączone) grupy.</summary>
    public readonly record struct GroupGrants(bool CanMarkMessagesRead, bool CanDeleteMessages, bool CanViewAllRecipients);
}
