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
    /// O2 (ADR-042) na prawdziwym procesie: token API wydany z sesji przeglądarki działa jako
    /// <c>Authorization: Bearer</c> bez cookie i bez antiforgery, nie zarządza tokenami, kontami ani hasłem,
    /// a po unieważnieniu daje 401.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_ApiTokens : E2ETests
    {
        public E2ETests_ApiTokens(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void BearerToken_WorksWithoutCookie_CannotManageAccounts_AndStopsAfterRevoke()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    using (admin)
                    {
                        var created = await admin.PostAsJsonAsync("api/account/tokens", new { name = "e2e ci", expiresInDays = 7 });
                        created.StatusCode.Should().Be(HttpStatusCode.OK);
                        var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement;
                        string token = body.GetProperty("value").GetString();
                        string tokenId = body.GetProperty("token").GetProperty("id").GetString();
                        token.Should().StartWith("fakesmtp_");

                        string list = await admin.GetStringAsync("api/account/tokens");
                        list.Should().Contain("e2e ci").And.NotContain(token);

                        using var api = new HttpClient(new HttpClientHandler { UseCookies = false })
                        {
                            BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, ""),
                        };
                        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                        (await api.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                        (await api.GetStringAsync("api/account/me")).Should().Contain("\"isAdministrator\":true");
                        (await api.GetAsync("api/admin/audit")).StatusCode.Should().Be(HttpStatusCode.OK, "administrator ma swój zakres");
                        // Zmiana stanu bez cookie i bez nagłówka antiforgery (brak ryzyka CSRF).
                        (await api.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.OK);

                        // Token nie zarządza tokenami, kontami, regułami ani hasłem.
                        (await api.GetAsync("api/account/tokens")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        (await api.PostAsJsonAsync("api/account/tokens", new { name = "x" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        (await api.GetAsync("api/admin/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        (await api.PostAsJsonAsync("api/account/change-password", new { currentPassword = "a", newPassword = "b", confirmPassword = "b" }))
                            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                        // Zły token = 401 z WWW-Authenticate: Bearer.
                        using var wrong = new HttpRequestMessage(HttpMethod.Get, "api/messages");
                        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token[..^4] + "AAAA");
                        var wrongResponse = await api.SendAsync(wrong);
                        wrongResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                        wrongResponse.Headers.WwwAuthenticate.Should().Contain(h => h.Scheme == "Bearer");

                        (await admin.DeleteAsync($"api/account/tokens/{tokenId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
                        (await api.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                        string audit = await admin.GetStringAsync("api/admin/audit?pageSize=200");
                        audit.Should().Contain("api_token.created").And.Contain("api_token.revoked").And.Contain("api_token.denied")
                            .And.NotContain(token.Split('_').OrderByDescending(x => x.Length).First()); // longest secret segment; the random token may contain '_' and give an empty segment
                        var items = JsonDocument.Parse(audit).RootElement.GetProperty("items").EnumerateArray().ToArray();
                        items.Should().Contain(e => e.GetProperty("action").GetString() == "message.deleted_all"
                                                    && e.GetProperty("channel").GetString() == "API");
                    }
                }).GetAwaiter().GetResult();
            });
        }
    }
}
