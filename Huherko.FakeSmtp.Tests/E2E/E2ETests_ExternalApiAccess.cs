using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// ADR-083: z włączoną bramką (domyślne ustawienie produkcyjne) zewnętrzny klient używa tylko tokenów API; sesja cookie
    /// działa w /api wyłącznie z panelu w przeglądarce (nagłówek Sec-Fetch-Site).
    /// </summary>
    public class E2ETests_ExternalApiAccess : E2ETests
    {
        public E2ETests_ExternalApiAccess(ITestOutputHelper output) : base(output)
        {
        }

        private static E2ETestOptions GateOn()
        {
            var options = new E2ETestOptions();
            options.EnvironmentVariables["ServerOptions__RequireApiTokenForExternalClients"] = "true";
            return options;
        }

        [Fact]
        public void CookieSession_IsRefusedOutsideThePanel_TokenWorks_AndPanelRequestsAreAccepted()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    using (admin)
                    {
                        // Skrypt z cookie (bez nagłówka przeglądarki): 401 i wskazówka o tokenie.
                        var refused = await admin.GetAsync("api/messages");
                        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        refused.Headers.WwwAuthenticate.Should().Contain(h => h.Scheme == "Bearer");
                        (await refused.Content.ReadAsStringAsync()).Should().Contain("API token");
                        (await admin.GetAsync("api/admin/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                        // To samo żądanie z panelu (przeglądarka dodaje Sec-Fetch-Site) działa.
                        admin.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
                        (await admin.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                        (await admin.GetAsync("api/admin/users")).StatusCode.Should().Be(HttpStatusCode.OK);

                        var created = await admin.PostAsJsonAsync("api/account/tokens", new { name = "gate", expiresInDays = 7 });
                        created.StatusCode.Should().Be(HttpStatusCode.OK);
                        string token = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("value").GetString();

                        // Cross-site nie jest panelem.
                        admin.DefaultRequestHeaders.Remove("Sec-Fetch-Site");
                        using (var cross = new HttpRequestMessage(HttpMethod.Get, "api/messages"))
                        {
                            cross.Headers.Add("Sec-Fetch-Site", "cross-site");
                            (await admin.SendAsync(cross)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        }

                        // Token działa bez cookie i bez nagłówka przeglądarki; opis API też.
                        using var api = new HttpClient(new HttpClientHandler { UseCookies = false })
                        {
                            BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, ""),
                        };
                        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        (await api.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                        string swagger = await api.GetStringAsync("api/v1/swagger.json");
                        swagger.Should().Contain("/api/messages").And.Contain("/api/admin/audit");

                        // Bez tokenu i bez sesji: 401.
                        using var anonymous = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, "") };
                        (await anonymous.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    }
                }).GetAwaiter().GetResult();
            }, GateOn());
        }
    }
}
