using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Entra
{
    /// <summary>
    /// Przepływ OpenID Connect „authorization code” z PKCE dla wskazanego dzierżawcy Entra ID (ADR-063, ADR-072).
    /// Sekret klienta (opcjonalny) pochodzi z konfiguracji: sekcja <c>Entra:Tenants:N</c> z <c>TenantId</c> równym
    /// Tenant ID dzierżawcy i <c>ClientSecret</c> (zmienne <c>Entra__Tenants__N__TenantId</c>, <c>Entra__Tenants__N__ClientSecret</c>).
    /// Dawny <c>Entra:ClientSecret</c> dotyczy najstarszego dzierżawcy. Sekret nie jest nigdzie zapisywany ani logowany.
    /// </summary>
    public sealed class EntraOidcClient : IEntraOidcClient
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> managers = new();
        private readonly IConfiguration configuration;
        private readonly ILogger<EntraOidcClient> logger;

        public EntraOidcClient(IConfiguration configuration, ILogger<EntraOidcClient> logger = null)
        {
            this.configuration = configuration;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<EntraOidcClient>.Instance;
        }

        public bool IsClientSecretConfigured(EntraTenant tenant) => !string.IsNullOrEmpty(SecretFor(tenant));

        /// <summary>Sekret dzierżawcy: wpis Entra:Tenants:N dopasowany po TenantId, a dla najstarszego dzierżawcy także dawny Entra:ClientSecret.</summary>
        private string SecretFor(EntraTenant tenant)
        {
            if (configuration == null || tenant == null)
            {
                return null;
            }

            foreach (IConfigurationSection section in configuration.GetSection("Entra:Tenants").GetChildren())
            {
                if (string.Equals(section["TenantId"]?.Trim(), tenant.TenantId, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(section["ClientSecret"]))
                {
                    return section["ClientSecret"];
                }
            }

            return tenant.UsesLegacySecret ? configuration["Entra:ClientSecret"] : null;
        }

        private ConfigurationManager<OpenIdConnectConfiguration> ManagerFor(string tenantId) =>
            managers.GetOrAdd(tenantId, t => new ConfigurationManager<OpenIdConnectConfiguration>(
                $"https://login.microsoftonline.com/{t}/v2.0/.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever(Http) { RequireHttps = true }));

        public async Task<string> BuildAuthorizationUrlAsync(EntraTenant settings, string redirectUri, string state, string nonce,
            string codeChallenge, CancellationToken cancellationToken)
        {
            OpenIdConnectConfiguration config = await ManagerFor(settings.TenantId).GetConfigurationAsync(cancellationToken);
            var query = new Dictionary<string, string>
            {
                ["client_id"] = settings.ClientId,
                ["response_type"] = "code",
                ["redirect_uri"] = redirectUri,
                ["response_mode"] = "query",
                ["scope"] = settings.Scopes,
                ["state"] = state,
                ["nonce"] = nonce,
                ["code_challenge"] = codeChallenge,
                ["code_challenge_method"] = "S256",
                ["prompt"] = "select_account",
            };
            return config.AuthorizationEndpoint + (config.AuthorizationEndpoint.Contains('?') ? "&" : "?")
                + string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        }

        public async Task<EntraIdentityClaims> RedeemCodeAsync(EntraTenant settings, string redirectUri, string code, string codeVerifier,
            string expectedNonce, CancellationToken cancellationToken)
        {
            try
            {
                OpenIdConnectConfiguration config = await ManagerFor(settings.TenantId).GetConfigurationAsync(cancellationToken);
                var form = new Dictionary<string, string>
                {
                    ["client_id"] = settings.ClientId,
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirectUri,
                    ["code_verifier"] = codeVerifier,
                    ["scope"] = settings.Scopes,
                };
                string secret = SecretFor(settings);
                if (!string.IsNullOrEmpty(secret))
                {
                    form["client_secret"] = secret;
                }

                using var response = await Http.PostAsync(config.TokenEndpoint, new FormUrlEncodedContent(form), cancellationToken);
                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    // Treść odpowiedzi może zawierać szczegóły żądania, więc do logu trafia tylko status.
                    logger.LogWarning("Entra ID token endpoint answered {Status}", (int)response.StatusCode);
                    return null;
                }

                using JsonDocument json = JsonDocument.Parse(body);
                if (!json.RootElement.TryGetProperty("id_token", out JsonElement idTokenElement) || idTokenElement.GetString() is not { Length: > 0 } idToken)
                {
                    return null;
                }

                var parameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = config.Issuer,
                    ValidateAudience = true,
                    ValidAudience = settings.ClientId,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(2),
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeys = config.SigningKeys,
                };
                var handler = new JwtSecurityTokenHandler();
                handler.ValidateToken(idToken, parameters, out SecurityToken validated);
                var jwt = (JwtSecurityToken)validated;

                string Claim(string type) => jwt.Claims.FirstOrDefault(c => c.Type == type)?.Value;
                if (!string.Equals(Claim("nonce"), expectedNonce, StringComparison.Ordinal))
                {
                    return null;
                }

                string tid = Claim("tid");
                string oid = Claim("oid");
                if (!string.Equals(tid, settings.TenantId, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(oid))
                {
                    return null;
                }

                return new EntraIdentityClaims
                {
                    TenantId = tid,
                    ObjectId = oid,
                    Upn = SignInName(jwt.Claims),
                };
            }
            catch (Exception e) when (e is SecurityTokenException || e is HttpRequestException || e is JsonException
                || e is InvalidOperationException || e is TaskCanceledException || e is ArgumentException)
            {
                logger.LogWarning("Entra ID sign-in could not be completed ({Error})", e.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// The sign-in name that may complete a pending link. Never the "email" claim (R4-P01): a guest account can carry any mail address.
        /// </summary>
        public static string SignInName(IEnumerable<Claim> claims)
        {
            List<Claim> list = claims.ToList();
            return list.FirstOrDefault(c => c.Type == "preferred_username")?.Value ?? list.FirstOrDefault(c => c.Type == "upn")?.Value;
        }

        public async Task<string> CheckDiscoveryAsync(EntraTenant settings, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(settings?.TenantId))
            {
                return "Tenant ID is not set.";
            }

            try
            {
                OpenIdConnectConfiguration config = await ManagerFor(settings.TenantId).GetConfigurationAsync(cancellationToken);
                if (string.IsNullOrEmpty(config.AuthorizationEndpoint) || string.IsNullOrEmpty(config.TokenEndpoint) || config.SigningKeys.Count == 0)
                {
                    return "The discovery document is incomplete.";
                }

                return null;
            }
            catch (Exception e) when (e is InvalidOperationException || e is HttpRequestException || e is TaskCanceledException || e is IOException)
            {
                return "The OpenID Connect discovery document could not be retrieved for this tenant.";
            }
        }
    }
}
