using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// ADR-083: dostęp zewnętrzny do API (skrypty, integracje, inne systemy) wyłącznie przez token API. Sesja cookie
    /// jest przeznaczona dla panelu WWW (łącznie z API Browserem, który działa w panelu): żądanie <c>/api/*</c>
    /// uwierzytelnione cookie musi pochodzić z przeglądarki użytkownika z tej samej witryny, co przeglądarka potwierdza
    /// nagłówkiem <c>Sec-Fetch-Site</c> (skrypt JavaScript na obcej stronie nie może go zmienić). Klient bez tego
    /// nagłówka (curl, biblioteki HTTP) dostaje 401 z <c>WWW-Authenticate: Bearer</c>. To reguła dostępu, nie bariera
    /// kryptograficzna: kto zna hasło, może uruchomić przeglądarkę; token pozostaje jedyną obsługiwaną drogą dla
    /// automatyzacji i ma ograniczenia, których sesja nie ma (wygasa, jest odwoływalny, ma audyt kanału API).
    /// </summary>
    public sealed class ExternalApiAccessMiddleware
    {
        private readonly RequestDelegate next;
        private readonly IOptionsMonitor<ServerOptions> options;

        public ExternalApiAccessMiddleware(RequestDelegate next, IOptionsMonitor<ServerOptions> options)
        {
            this.next = next;
            this.options = options;
        }

        /// <summary>Czy żądanie pochodzi ze strony panelu w przeglądarce (ta sama witryna albo ręczne wejście na adres).</summary>
        public static bool IsPanelRequest(HttpRequest request)
        {
            string site = request.Headers["Sec-Fetch-Site"].ToString();
            return string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(site, "none", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldReject(HttpContext context, bool enabled) =>
            enabled
            && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && AppAuth.IsInteractive(context.User)
            && !IsPanelRequest(context.Request);

        public async Task InvokeAsync(HttpContext context)
        {
            if (ShouldReject(context, options.CurrentValue.RequireApiTokenForExternalClients))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer realm=\"Huherko FakeSMTP\"";
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    errors = new[] { "The API accepts external clients only with an API token (Authorization: Bearer ...). A browser session is for the web panel." },
                }));
                return;
            }

            await next(context);
        }
    }

    /// <summary>
    /// ADR-083: opis OpenAPI (<c>/api/v1/swagger.json</c>) zawiera dla zalogowanego tylko operacje, do których ma dostęp
    /// według polityk autoryzacji endpointów (rola, uprawnienia), więc API Browser pokazuje wyłącznie to, co użytkownik
    /// może wykonać. Serwer i tak egzekwuje dostęp przy każdym wywołaniu; filtr dotyczy tylko widoczności.
    /// Operacji bez dopasowanego endpointu nie ukrywamy.
    /// </summary>
    public sealed class OpenApiAccessFilterMiddleware
    {
        private static readonly Regex RouteParameter = new(@"\{\*?([^}:?=]+)[^}]*\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly RequestDelegate next;
        private Dictionary<string, Endpoint> endpoints;

        public OpenApiAccessFilterMiddleware(RequestDelegate next)
        {
            this.next = next;
        }

        public static string NormalizeTemplate(string template)
        {
            string path = "/" + (template ?? string.Empty).Trim('/');
            path = RouteParameter.Replace(path, "{$1}");
            return path.TrimEnd('/').ToLowerInvariant();
        }

        private static bool IsDocumentRequest(HttpContext context) =>
            HttpMethods.IsGet(context.Request.Method)
            && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && context.Request.Path.Value.EndsWith("/swagger.json", StringComparison.OrdinalIgnoreCase);

        public async Task InvokeAsync(HttpContext context)
        {
            if (!IsDocumentRequest(context))
            {
                await next(context);
                return;
            }

            Stream original = context.Response.Body;
            using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            try
            {
                await next(context);
            }
            finally
            {
                context.Response.Body = original;
            }

            buffer.Position = 0;
            byte[] bytes = buffer.ToArray();
            if (context.Response.StatusCode == StatusCodes.Status200OK && bytes.Length > 0 && context.User?.Identity?.IsAuthenticated == true)
            {
                try
                {
                    bytes = System.Text.Encoding.UTF8.GetBytes((await FilterAsync(context, System.Text.Encoding.UTF8.GetString(bytes))));
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException)
                {
                    // Nie udało się przefiltrować: nie zwracamy niefiltrowanego opisu użytkownikowi bez uprawnień administratora.
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    bytes = Array.Empty<byte>();
                }
            }

            context.Response.ContentLength = bytes.Length;
            await original.WriteAsync(bytes);
        }

        private Dictionary<string, Endpoint> Endpoints(HttpContext context)
        {
            if (endpoints != null)
            {
                return endpoints;
            }

            var map = new Dictionary<string, Endpoint>(StringComparer.Ordinal);
            foreach (RouteEndpoint endpoint in context.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
            {
                var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
                if (methods == null)
                {
                    continue;
                }

                foreach (string method in methods)
                {
                    map[method.ToLowerInvariant() + " " + NormalizeTemplate(endpoint.RoutePattern.RawText)] = endpoint;
                }
            }

            endpoints = map;
            return map;
        }

        private async Task<string> FilterAsync(HttpContext context, string json)
        {
            var document = JsonNode.Parse(json)?.AsObject();
            var paths = document?["paths"]?.AsObject();
            if (paths == null)
            {
                return json;
            }

            var map = Endpoints(context);
            var provider = context.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            var cache = new Dictionary<Endpoint, bool>();

            foreach (string path in paths.Select(p => p.Key).ToList())
            {
                var item = paths[path]?.AsObject();
                if (item == null)
                {
                    continue;
                }

                foreach (string method in item.Select(p => p.Key).ToList())
                {
                    if (!map.TryGetValue(method.ToLowerInvariant() + " " + NormalizeTemplate(path), out Endpoint endpoint))
                    {
                        continue;
                    }

                    if (!cache.TryGetValue(endpoint, out bool allowed))
                    {
                        allowed = await IsAllowedAsync(endpoint, context.User, provider, authorization);
                        cache[endpoint] = allowed;
                    }

                    if (!allowed)
                    {
                        item.Remove(method);
                    }
                }

                if (!item.Any(p => HttpMethodNames.Contains(p.Key)))
                {
                    paths.Remove(path);
                }
            }

            return document.ToJsonString();
        }

        private static readonly HashSet<string> HttpMethodNames = new(StringComparer.OrdinalIgnoreCase)
            { "get", "put", "post", "delete", "options", "head", "patch", "trace" };

        internal static async Task<bool> IsAllowedAsync(Endpoint endpoint, System.Security.Claims.ClaimsPrincipal user,
            IAuthorizationPolicyProvider provider, IAuthorizationService authorization)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null)
            {
                return true;
            }

            IReadOnlyList<IAuthorizeData> data = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            AuthorizationPolicy policy = data.Count > 0
                ? await AuthorizationPolicy.CombineAsync(provider, data)
                : await provider.GetFallbackPolicyAsync();
            if (policy == null)
            {
                return true;
            }

            return (await authorization.AuthorizeAsync(user, policy)).Succeeded;
        }
    }
}
