using System;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// ADR-076: passkey (poświadczenie WebAuthn/FIDO2) konta lokalnego, używany jako drugi składnik logowania.
    /// Przechowujemy wyłącznie klucz publiczny; klucz prywatny nigdy nie opuszcza urządzenia użytkownika.
    /// </summary>
    public class UserPasskey
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public virtual AppUser User { get; set; }

        /// <summary>Identyfikator poświadczenia nadany przez authenticator (unikalny w całej bazie).</summary>
        [Required, MaxLength(1024)]
        public byte[] CredentialId { get; set; }

        /// <summary>Klucz publiczny w formacie COSE.</summary>
        [Required, MaxLength(2048)]
        public byte[] PublicKey { get; set; }

        /// <summary>Licznik podpisów (0 u authenticatorów, które go nie prowadzą, np. passkeys synchronizowane).</summary>
        public long SignCount { get; set; }

        /// <summary>Nazwa nadana przez użytkownika, np. „Windows Hello”, „Telefon”.</summary>
        [Required, MaxLength(100)]
        public string Name { get; set; }

        /// <summary>AAGUID modelu authenticatora (same zera, gdy attestation nie jest przekazywane).</summary>
        public Guid AaGuid { get; set; }

        /// <summary>Transporty zgłoszone przez przeglądarkę, rozdzielone przecinkami (internal, hybrid, usb, nfc, ble).</summary>
        [MaxLength(100)]
        public string Transports { get; set; }

        /// <summary>Flaga BE: passkey może być synchronizowany między urządzeniami (nie jest ściśle związany z jednym).</summary>
        public bool IsBackupEligible { get; set; }

        /// <summary>Flaga BS: passkey jest teraz zsynchronizowany/kopiowany do chmury dostawcy.</summary>
        public bool IsBackedUp { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? LastUsedAt { get; set; }
    }
}
