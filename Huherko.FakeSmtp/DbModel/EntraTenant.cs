using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Konfiguracja jednego dzierżawcy (tenanta) Microsoft Entra ID (ADR-072). Administrator może dodać wielu; każdy ma własny
    /// przycisk na stronie logowania. Sekret klienta nie jest przechowywany w bazie: pochodzi z konfiguracji serwera
    /// (<c>Entra:Tenants:N:ClientSecret</c> dopasowany po <c>Entra:Tenants:N:TenantId</c>).
    /// </summary>
    public class EntraTenant
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Nazwa na przycisku logowania i na listach (np. „Contoso”).</summary>
        public string Name { get; set; }

        /// <summary>Identyfikator katalogu (GUID, małe litery), unikalny w tabeli. „common” i „organizations” są odrzucane.</summary>
        public string TenantId { get; set; }

        /// <summary>Identyfikator aplikacji (GUID) zarejestrowanej w tym dzierżawcy.</summary>
        public string ClientId { get; set; }

        /// <summary>Zakresy OIDC rozdzielone spacją; dozwolone: openid, profile, email.</summary>
        public string Scopes { get; set; } = "openid profile email";

        /// <summary>Adres przekierowania. Pusty = wyliczany z adresu żądania (zalecane ustawić jawnie).</summary>
        public string RedirectUri { get; set; }

        /// <summary>Wyłączony dzierżawca nie ma przycisku logowania i nie przyjmuje logowań; powiązania kont zostają.</summary>
        public bool IsEnabled { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Tylko w pamięci: najstarszy dzierżawca może użyć dawnego sekretu <c>Entra:ClientSecret</c> (zgodność wsteczna).</summary>
        public bool UsesLegacySecret { get; set; }
    }
}
