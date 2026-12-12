using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Entra
{
    /// <summary>Zweryfikowane oświadczenia z id_token Entra ID. Grupy i role z tokenu są celowo ignorowane (ADR-063).</summary>
    public sealed class EntraIdentityClaims
    {
        public string TenantId { get; init; }

        public string ObjectId { get; init; }

        public string Upn { get; init; }
    }

    /// <summary>Rozmowa z dostawcą tożsamości. Wydzielona, żeby logikę powiązań testować bez sieci.</summary>
    public interface IEntraOidcClient
    {
        Task<string> BuildAuthorizationUrlAsync(EntraTenant tenant, string redirectUri, string state, string nonce,
            string codeChallenge, CancellationToken cancellationToken);

        /// <summary>Wymienia kod na id_token i go waliduje (podpis, wystawca, odbiorca, ważność, nonce, dzierżawca). Null = odrzucony.</summary>
        Task<EntraIdentityClaims> RedeemCodeAsync(EntraTenant tenant, string redirectUri, string code, string codeVerifier,
            string expectedNonce, CancellationToken cancellationToken);

        /// <summary>Pobiera dokument konfiguracji OIDC dzierżawcy. Zwraca komunikat błędu albo null przy powodzeniu.</summary>
        Task<string> CheckDiscoveryAsync(EntraTenant tenant, CancellationToken cancellationToken);

        /// <summary>Czy w konfiguracji serwera jest sekret klienta dla tego dzierżawcy (jego wartość nigdy nie jest zwracana).</summary>
        bool IsClientSecretConfigured(EntraTenant tenant);
    }

    public enum EntraSignInOutcome
    {
        Succeeded,
        Disabled,
        TenantMismatch,
        NotLinked,
        AccountDisabled,
    }

    public sealed class EntraSignInResult
    {
        public EntraSignInOutcome Outcome { get; init; }

        public AppUser User { get; init; }

        public bool Succeeded => Outcome == EntraSignInOutcome.Succeeded;
    }

    /// <summary>Ustawienia wspólne dla wszystkich dzierżawców (ADR-072).</summary>
    public sealed class EntraSettingsView
    {
        /// <summary>Czy co najmniej jeden dzierżawca jest włączony (strona logowania pokazuje wtedy przyciski).</summary>
        public bool IsEnabled { get; set; }

        public bool LocalLoginEnabled { get; set; }

        public int TenantCount { get; set; }

        /// <summary>Adres, który trzeba zarejestrować w Entra ID jako Redirect URI, gdy nie ustawiono go jawnie.</summary>
        public string CallbackPath { get; set; } = "api/account/entra/callback";
    }

    public sealed class EntraSettingsInput
    {
        public bool LocalLoginEnabled { get; set; } = true;
    }

    public sealed class EntraTenantView
    {
        public Guid Id { get; set; }

        public string Name { get; set; }

        public string TenantId { get; set; }

        public string ClientId { get; set; }

        public string Scopes { get; set; }

        public string RedirectUri { get; set; }

        public bool IsEnabled { get; set; }

        /// <summary>Czy w konfiguracji serwera jest sekret klienta tego dzierżawcy (wartość nigdy nie jest zwracana).</summary>
        public bool ClientSecretConfigured { get; set; }

        /// <summary>Liczba kont powiązanych z tym dzierżawcą (także oczekujących).</summary>
        public int LinkedAccounts { get; set; }
    }

    public sealed class EntraTenantInput
    {
        public string Name { get; set; }

        public string TenantId { get; set; }

        public string ClientId { get; set; }

        public string Scopes { get; set; }

        public string RedirectUri { get; set; }

        public bool IsEnabled { get; set; }
    }

    /// <summary>Dzierżawca widoczny na stronie logowania (bez żadnych danych konfiguracji poza nazwą).</summary>
    public sealed class EntraTenantChoice
    {
        public Guid Id { get; set; }

        public string Name { get; set; }
    }

    public sealed class EntraLinkView
    {
        public Guid UserId { get; set; }

        public string UserName { get; set; }

        public string TenantId { get; set; }

        /// <summary>Nazwa skonfigurowanego dzierżawcy (null, jeśli jego konfigurację usunięto).</summary>
        public string TenantName { get; set; }

        public string ObjectId { get; set; }

        public string ExpectedUpn { get; set; }

        public bool IsPending => string.IsNullOrEmpty(ObjectId);

        public DateTime CreatedAt { get; set; }

        public DateTime? LinkedAt { get; set; }

        public DateTime? LastLoginAt { get; set; }
    }

    public sealed class EntraLinkInput
    {
        /// <summary>Tenant ID (GUID) skonfigurowanego dzierżawcy. Pusty = jedyny skonfigurowany dzierżawca.</summary>
        public string TenantId { get; set; }

        /// <summary>UPN/e-mail użytkownika w Entra ID, dopasowany raz przy pierwszym logowaniu.</summary>
        public string ExpectedUpn { get; set; }

        /// <summary>Identyfikator obiektu (GUID), jeśli administrator go zna; wtedy liczy się od razu.</summary>
        public string ObjectId { get; set; }
    }

    public sealed class EntraOperationResult<T>
    {
        public bool Succeeded => Errors.Count == 0;

        public T Value { get; init; }

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public bool NotFound { get; init; }

        public static EntraOperationResult<T> Ok(T value) => new() { Value = value };

        public static EntraOperationResult<T> Fail(params string[] errors) => new() { Errors = errors };

        public static EntraOperationResult<T> Missing() => new() { NotFound = true, Errors = new[] { "Not found." } };
    }
}
