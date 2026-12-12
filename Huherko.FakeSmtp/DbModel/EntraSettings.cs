using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Globalne ustawienia logowania Microsoft Entra ID (ADR-063, ADR-072). Jeden wiersz (<see cref="SingletonId"/>).
    /// Od ADR-072 dzierżawcy są w tabeli <see cref="EntraTenant"/>; z tego wiersza używana jest tylko flaga
    /// <see cref="LocalLoginEnabled"/>. Pola <see cref="IsEnabled"/>, <see cref="TenantId"/>, <see cref="ClientId"/>,
    /// <see cref="Scopes"/> i <see cref="RedirectUri"/> są dawnym (jednodzierżawcowym) układem: migracja kopiuje je do
    /// <see cref="EntraTenant"/>, a kod ich już nie czyta.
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
