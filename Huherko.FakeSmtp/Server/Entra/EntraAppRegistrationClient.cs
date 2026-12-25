using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Huherko.FakeSmtp.Server.Entra
{
    /// <summary>The code that the administrator types at Microsoft. <see cref="DeviceCode"/> stays on the server.</summary>
    public sealed record EntraDeviceCode(string DeviceCode, string UserCode, string VerificationUri, int ExpiresIn, int Interval);

    public enum EntraTokenOutcome
    {
        Pending,
        SlowDown,
        Declined,
        Expired,
        Failed,
        Succeeded,
    }

    /// <summary>Answer of the token endpoint. The access token is used once and never stored or logged.</summary>
    public sealed record EntraSetupToken(EntraTokenOutcome Outcome, string AccessToken = null, string TenantId = null, string UserName = null);

    /// <summary>Result of the registration: the client ID, or a message for the administrator.</summary>
    public sealed record EntraRegisteredApp(string ClientId, string Error);

    /// <summary>The calls to Microsoft that create the application (ADR-100). Separate, so that the flow can be tested without a network.</summary>
    public interface IEntraAppRegistrationClient
    {
        /// <summary>Whether the program has a setup application, so that the administrator can sign in with a code.</summary>
        bool IsAvailable { get; }

        /// <summary>Null when Microsoft could not be reached or refused the request.</summary>
        Task<EntraDeviceCode> RequestDeviceCodeAsync(CancellationToken cancellationToken);

        Task<EntraSetupToken> RedeemDeviceCodeAsync(string deviceCode, CancellationToken cancellationToken);

        Task<EntraRegisteredApp> CreateApplicationAsync(string accessToken, string displayName, string redirectUri, CancellationToken cancellationToken);
    }

    public sealed class EntraAppRegistrationClient : IEntraAppRegistrationClient
    {
        /// <summary>
        /// "Microsoft Graph Command Line Tools", the application of Microsoft that Graph PowerShell uses. It exists in every tenant, so
        /// nobody has to register anything first (owner's decision). <c>Entra:SetupClientId</c> replaces it with an own application.
        /// </summary>
        public const string DefaultSetupClientId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

        public const string SetupScope = "openid profile https://graph.microsoft.com/AppRegistration.Create";

        private const string Authority = "https://login.microsoftonline.com/organizations/oauth2/v2.0/";
        private const string GraphApplications = "https://graph.microsoft.com/v1.0/applications";
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

        private readonly HttpClient http;
        private readonly string clientId;
        private readonly ILogger<EntraAppRegistrationClient> logger;

        public EntraAppRegistrationClient(IConfiguration configuration, ILogger<EntraAppRegistrationClient> logger)
            : this(configuration, logger, SharedHttp)
        {
        }

        internal EntraAppRegistrationClient(IConfiguration configuration, ILogger<EntraAppRegistrationClient> logger, HttpClient http)
        {
            this.http = http;
            this.logger = logger;
            string configured = configuration?["Entra:SetupClientId"];
            clientId = string.IsNullOrWhiteSpace(configured) ? DefaultSetupClientId : configured.Trim();
        }

        public bool IsAvailable => Guid.TryParse(clientId, out _);

        public async Task<EntraDeviceCode> RequestDeviceCodeAsync(CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await http.PostAsync(Authority + "devicecode",
                    Form(("client_id", clientId), ("scope", SetupScope)), cancellationToken);
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                JsonElement root = json.RootElement;
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Entra ID setup: the device code request was answered with {Status} {Error}", (int)response.StatusCode, ErrorCode(root));
                    return null;
                }

                string page = root.GetProperty("verification_uri").GetString();
                if (!Uri.TryCreate(page, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    return null;
                }

                return new EntraDeviceCode(root.GetProperty("device_code").GetString(), root.GetProperty("user_code").GetString(), page,
                    root.GetProperty("expires_in").GetInt32(), root.TryGetProperty("interval", out JsonElement interval) ? interval.GetInt32() : 5);
            }
            catch (Exception e) when (IsExpected(e, cancellationToken))
            {
                logger.LogWarning("Entra ID setup: the device code request failed ({Error})", e.GetType().Name);
                return null;
            }
        }

        public async Task<EntraSetupToken> RedeemDeviceCodeAsync(string deviceCode, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await http.PostAsync(Authority + "token",
                    Form(("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("client_id", clientId), ("device_code", deviceCode)), cancellationToken);
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                JsonElement root = json.RootElement;
                if (!response.IsSuccessStatusCode)
                {
                    string error = ErrorCode(root);
                    EntraTokenOutcome outcome = error switch
                    {
                        "authorization_pending" => EntraTokenOutcome.Pending,
                        "slow_down" => EntraTokenOutcome.SlowDown,
                        "authorization_declined" or "access_denied" => EntraTokenOutcome.Declined,
                        "expired_token" => EntraTokenOutcome.Expired,
                        _ => EntraTokenOutcome.Failed,
                    };
                    if (outcome == EntraTokenOutcome.Failed)
                    {
                        logger.LogWarning("Entra ID setup: the token request was answered with {Status} {Error}", (int)response.StatusCode, error);
                    }

                    return new EntraSetupToken(outcome);
                }

                // The id_token comes straight from Microsoft over TLS in answer to our own request, so its signature needs no check
                // (OpenID Connect Core 3.1.3.7). It only tells in which tenant the application is about to be created.
                JwtSecurityToken idToken = new JwtSecurityTokenHandler().ReadJwtToken(root.GetProperty("id_token").GetString());
                string Claim(string type) => idToken.Claims.FirstOrDefault(c => c.Type == type)?.Value;
                string accessToken = root.GetProperty("access_token").GetString();
                return string.IsNullOrEmpty(accessToken) || !Guid.TryParse(Claim("tid"), out Guid tenant)
                    ? new EntraSetupToken(EntraTokenOutcome.Failed)
                    : new EntraSetupToken(EntraTokenOutcome.Succeeded, accessToken, tenant.ToString("D"), Claim("preferred_username"));
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // A short network failure does not end the flow: the code stays valid and the next poll tries again.
                logger.LogWarning("Entra ID setup: the token request failed ({Error})", e.GetType().Name);
                return new EntraSetupToken(EntraTokenOutcome.Pending);
            }
            catch (Exception e) when (IsExpected(e, cancellationToken))
            {
                logger.LogWarning("Entra ID setup: the token answer could not be read ({Error})", e.GetType().Name);
                return new EntraSetupToken(EntraTokenOutcome.Failed);
            }
        }

        public async Task<EntraRegisteredApp> CreateApplicationAsync(string accessToken, string displayName, string redirectUri, CancellationToken cancellationToken)
        {
            // A redirect address of the type "public client": the sign-in uses PKCE without a secret, and for the type "web"
            // Microsoft demands a secret (AADSTS7000218).
            var body = new
            {
                displayName,
                signInAudience = "AzureADMyOrg",
                publicClient = new { redirectUris = new[] { redirectUri } },
                requiredResourceAccess = new[]
                {
                    new
                    {
                        resourceAppId = "00000003-0000-0000-c000-000000000000", // Microsoft Graph
                        resourceAccess = new[]
                        {
                            new { id = "37f7f235-527c-4136-accd-4a02d197296e", type = "Scope" }, // openid
                            new { id = "14dad69e-099b-42c9-810b-d002981feec1", type = "Scope" }, // profile
                            new { id = "64a6cdd6-aab1-4aaf-94b8-3cc8405e90d0", type = "Scope" }, // email
                        },
                    },
                },
            };
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, GraphApplications) { Content = JsonContent.Create(body) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                    return new EntraRegisteredApp(json.RootElement.GetProperty("appId").GetString(), null);
                }

                logger.LogWarning("Entra ID setup: Microsoft Graph answered {Status} to the registration", (int)response.StatusCode);
                return new EntraRegisteredApp(null, response.StatusCode == HttpStatusCode.Forbidden
                    ? "Microsoft refused to create the application. The account needs the role Application Developer or Cloud Application Administrator."
                    : $"Microsoft did not accept the application (HTTP {(int)response.StatusCode}). Check that the redirect URI is allowed in your organisation.");
            }
            catch (Exception e) when (IsExpected(e, cancellationToken))
            {
                logger.LogWarning("Entra ID setup: the registration failed ({Error})", e.GetType().Name);
                return new EntraRegisteredApp(null, "The answer of Microsoft was not received. Check in the Entra admin center whether the application exists before you try again.");
            }
        }

        private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
            new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

        private static string ErrorCode(JsonElement root) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

        private static bool IsExpected(Exception e, CancellationToken cancellationToken) =>
            e is HttpRequestException || e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is ArgumentException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested);
    }
}
