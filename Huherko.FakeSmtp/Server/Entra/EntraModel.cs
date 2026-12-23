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

    /// <summary>Settings that are common to all tenants.</summary>
    public sealed class EntraSettingsView
    {
        /// <summary>Whether at least one tenant is enabled (the sign-in page then shows the buttons).</summary>
        public bool IsEnabled { get; set; }

        public bool LocalLoginEnabled { get; set; }

        public int TenantCount { get; set; }

        /// <summary>Address to register in Entra ID as the redirect URI when none is set explicitly.</summary>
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

        /// <summary>
        /// Whether the server configuration has the client secret of this tenant (the value is never returned).
        /// </summary>
        public bool ClientSecretConfigured { get; set; }

        /// <summary>Number of accounts linked with this tenant (also pending ones).</summary>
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

    /// <summary>Tenant that the sign-in page shows (no configuration data except the name).</summary>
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

        /// <summary>Name of the configured tenant (null when its configuration was deleted).</summary>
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
        /// <summary>Tenant ID (GUID) of a configured tenant. Empty = the only configured tenant.</summary>
        public string TenantId { get; set; }

        /// <summary>UPN/e-mail of the user in Entra ID, matched once at the first sign-in.</summary>
        public string ExpectedUpn { get; set; }

        /// <summary>Object id (GUID), if the administrator knows it; it then counts at once.</summary>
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
