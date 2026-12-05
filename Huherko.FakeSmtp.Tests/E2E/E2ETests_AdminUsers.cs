using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 4 na prawdziwym procesie: administrator zarządza kontami przez /api/admin/users, zwykły User
    /// dostaje 403 na endpointach administracyjnych, uprawnienia do usuwania/oznaczania działają po nadaniu,
    /// reset hasła wymusza zmianę, hasła nie wracają w odpowiedziach.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_AdminUsers : E2ETests
    {
        private const string BobTemp = "Tymczasowe-Haslo-Zielone-2026";
        private const string BobOwn = "Wlasne-Haslo-Niebieskie-Nowe7";
        private const string BobReset = "Reset-Haslo-Czerwone-Drugie8";

        public E2ETests_AdminUsers(ITestOutputHelper output) : base(output)
        {
        }

        private static HttpClient NewClient(Uri baseUrl, out CookieContainer cookies)
        {
            cookies = new CookieContainer();
            return new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
            {
                BaseAddress = E2EAuthHelper.Combine(baseUrl, ""),
            };
        }

        private static async Task<HttpClient> LoginAs(Uri baseUrl, string userName, string password)
        {
            var client = NewClient(baseUrl, out var cookies);
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, userName, password);
            return client;
        }

        private static async Task<HttpResponseMessage> ChangePassword(HttpClient client, string current, string next) =>
            await client.PostAsJsonAsync("api/account/change-password",
                new { currentPassword = current, newPassword = next, confirmPassword = next });

        [Fact]
        public void Administrator_ManagesUsers_AndUserIsDeniedAdministrativeEndpoints()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                    // Tworzenie użytkownika z hasłem tymczasowym; odpowiedź bez hasła/hasha.
                    var created = await admin.PostAsJsonAsync("api/admin/users", new
                    {
                        userName = "bob",
                        displayName = "Bob",
                        role = "User",
                        password = BobTemp,
                        confirmPassword = BobTemp,
                    });
                    created.StatusCode.Should().Be(HttpStatusCode.Created);
                    string createdJson = await created.Content.ReadAsStringAsync();
                    createdJson.Should().NotContain(BobTemp).And.NotContain("passwordHash").And.NotContain("securityStamp");
                    Guid bobId = JsonDocument.Parse(createdJson).RootElement.GetProperty("id").GetGuid();

                    (await admin.PostAsJsonAsync("api/admin/users", new { userName = "BOB", role = "User", password = BobTemp, confirmPassword = BobTemp }))
                        .StatusCode.Should().Be(HttpStatusCode.Conflict);

                    string list = await admin.GetStringAsync("api/admin/users");
                    list.Should().Contain("\"userName\":\"bob\"").And.Contain("\"mustChangePassword\":true").And.NotContain(BobTemp);

                    // Pierwsze logowanie: wymuszona zmiana hasła blokuje resztę API.
                    var bob = await LoginAs(context.BaseUrl, "bob", BobTemp);
                    (await bob.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await ChangePassword(bob, BobTemp, BobOwn)).StatusCode.Should().Be(HttpStatusCode.OK);
                    bob = await LoginAs(context.BaseUrl, "bob", BobOwn);
                    (await bob.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await bob.GetStringAsync("api/account/me")).Should().Contain("\"isAdministrator\":false")
                        .And.Contain("\"canDeleteMessages\":false");

                    // Zwykły User: 403 na endpointach administracyjnych (egzekwowane na serwerze).
                    foreach (string path in new[] { "api/admin/users", $"api/admin/users/{bobId}", "api/sessions", "api/serverlog" })
                    {
                        (await bob.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
                    }

                    (await bob.PostAsJsonAsync("api/admin/users", new { userName = "eve", role = "Administrator", password = BobTemp, confirmPassword = BobTemp }))
                        .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.PutAsJsonAsync($"api/admin/users/{bobId}", new { role = "Administrator" }))
                        .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.PostAsJsonAsync("api/server", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.PostAsync("api/messages/markAllRead", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.PutAsync("api/messages", new StringContent("Subject: x\r\n\r\nbody", Encoding.ASCII, "message/rfc822")))
                        .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await bob.PostAsync("api/messages/send", new StringContent("<p>x</p>", Encoding.UTF8, "text/html")))
                        .StatusCode.Should().Be(HttpStatusCode.Forbidden);

                    string bobServer = await bob.GetStringAsync("api/server");
                    bobServer.Should().Contain("\"users\":[]").And.Contain("\"relayPassword\":null");
                    string adminServer = await admin.GetStringAsync("api/server");
                    adminServer.Should().Contain("\"relayPassword\":null");
                    (await bob.GetStringAsync("api/admin/users").ContinueWith(t => t.IsFaulted)).Should().BeTrue();

                    // Nadanie uprawnienia usuwania: sesja boba unieważniona, po ponownym logowaniu DELETE działa.
                    var grant = await admin.PutAsJsonAsync($"api/admin/users/{bobId}", new { canDeleteMessages = true });
                    grant.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await bob.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    bob = await LoginAs(context.BaseUrl, "bob", BobOwn);
                    (await bob.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await bob.PostAsync("api/messages/markAllRead", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                    // Administrator nie odbierze sobie roli ani nie wyłączy siebie (ostatni administrator).
                    string me = await admin.GetStringAsync("api/admin/users");
                    Guid adminId = JsonDocument.Parse(me).RootElement.EnumerateArray()
                        .First(u => u.GetProperty("userName").GetString() == E2EAuthHelper.AdminUser).GetProperty("id").GetGuid();
                    (await admin.PutAsJsonAsync($"api/admin/users/{adminId}", new { role = "User" }))
                        .StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await admin.PutAsJsonAsync($"api/admin/users/{adminId}", new { isEnabled = false }))
                        .StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await admin.DeleteAsync($"api/admin/users/{adminId}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await admin.GetAsync("api/admin/users")).StatusCode.Should().Be(HttpStatusCode.OK, "administrator nadal ma dostęp");

                    // Reset hasła: stara sesja nieważna, stare hasło nie działa, nowe wymusza zmianę.
                    var reset = await admin.PostAsJsonAsync($"api/admin/users/{bobId}/reset-password",
                        new { newPassword = BobReset, confirmPassword = BobReset });
                    reset.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await reset.Content.ReadAsStringAsync()).Should().NotContain(BobReset);
                    (await bob.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    var oldPassword = NewClient(context.BaseUrl, out var oldCookies);
                    (await E2EAuthHelper.TryLoginAsync(oldPassword, oldCookies, context.BaseUrl, "bob", BobOwn))
                        .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    bob = await LoginAs(context.BaseUrl, "bob", BobReset);
                    (await bob.GetStringAsync("api/account/me")).Should().Contain("\"mustChangePassword\":true");

                    // Wyłączenie: logowanie niemożliwe. Usunięcie: konto znika.
                    (await admin.PutAsJsonAsync($"api/admin/users/{bobId}", new { isEnabled = false }))
                        .StatusCode.Should().Be(HttpStatusCode.OK);
                    var disabled = NewClient(context.BaseUrl, out var disabledCookies);
                    (await E2EAuthHelper.TryLoginAsync(disabled, disabledCookies, context.BaseUrl, "bob", BobReset))
                        .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    (await admin.DeleteAsync($"api/admin/users/{bobId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
                    (await admin.GetAsync($"api/admin/users/{bobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
                }).GetAwaiter().GetResult();
            });
        }

        [Fact]
        public void AdminUsersApi_RequiresAntiforgeryHeader()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    admin.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");

                    (await admin.PostAsJsonAsync("api/admin/users", new { userName = "csrf", role = "User", password = BobTemp, confirmPassword = BobTemp }))
                        .StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    (await admin.GetStringAsync("api/admin/users")).Should().NotContain("\"csrf\"");
                }).GetAwaiter().GetResult();
            });
        }
    }
}
