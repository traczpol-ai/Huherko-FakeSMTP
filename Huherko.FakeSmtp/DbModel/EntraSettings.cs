using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Ustawienia logowania Microsoft Entra ID (ADR-063). Jeden wiersz (<see cref="SingletonId"/>). Sekret klienta nie jest
    /// przechowywany w bazie: pochodzi z konfiguracji (<c>Entra:ClientSecret</c>).
    /// </summary>
    public class EntraSettings
    {
        public const int SingletonId = 1;

        public int Id { get; set; } = SingletonId;

        /// <summary>Logowanie przez Entra ID włączone (przycisk na stronie logowania).</summary>
        public bool IsEnabled { get; set; }

        /// <summary>Identyfikator katalogu (GUID). Obsługiwany jest jeden dzierżawca; „common” i „organizations” są odrzucane.</summary>
        public string TenantId { get; set; }

        /// <summary>Identyfikator aplikacji (GUID) zarejestrowanej w Entra ID.</summary>
        public string ClientId { get; set; }

        /// <summary>Zakresy OIDC rozdzielone spacją; dozwolone: openid, profile, email.</summary>
        public string Scopes { get; set; } = "openid profile email";

        /// <summary>Adres przekierowania. Pusty = wyliczany z adresu żądania (zalecane ustawić jawnie).</summary>
        public string RedirectUri { get; set; }

        /// <summary>Logowanie hasłem dla zwykłych użytkowników. Administratorzy mogą zawsze logować się lokalnie.</summary>
        public bool LocalLoginEnabled { get; set; } = true;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
