using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 3c na prawdziwym procesie: Web UI, REST API, Swagger i SignalR zamknięte dla niezalogowanych,
    /// logowanie cookie z antiforgery, CSRF na API, wylogowanie i blokada po nieudanych próbach.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebAuth : E2ETests
    {
        public E2ETests_WebAuth(ITestOutputHelper output) : base(output)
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

        [Fact]
        public void Anonymous_IsDenied_ForApiSwaggerAndSignalR_ButLoginPageAndSetupAreReachable()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    using var client = NewClient(context.BaseUrl, out _);

                    foreach (string path in new[] { "api/messages", "api/server", "api/sessions", "api/mailboxes", "api/serverlog", "api", "api/v1/swagger.json" })
                    {
                        (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, path);
                    }

                    (await client.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    (await client.PostAsync("hubs/notifications/negotiate?negotiateVersion=1", null)).StatusCode
                        .Should().Be(HttpStatusCode.Unauthorized);

                    (await client.GetAsync("")).StatusCode.Should().Be(HttpStatusCode.OK, "SPA (strona logowania) jest publiczna");
                    var me = await client.GetStringAsync("api/account/me");
                    me.Should().Contain("\"isAuthenticated\":false").And.Contain("\"setupRequired\":true");
                    (await client.GetAsync("setup")).StatusCode.Should().Be(HttpStatusCode.OK);

                    var hub = new HubConnectionBuilder().WithUrl(E2EAuthHelper.Combine(context.BaseUrl, "hubs/notifications")).Build();
                    Func<Task> connect = () => hub.StartAsync();
                    await connect.Should().ThrowAsync<HttpRequestException>();
                }).GetAwaiter().GetResult();
            });
        }

        [Fact]
        public void Login_RequiresAntiforgery_ProtectsApiAgainstCsrf_AndLogoutEndsSession()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    using var client = NewClient(context.BaseUrl, out var cookies);
                    await E2EAuthHelper.EnsureAdminAsync(client, context.BaseUrl);

                    (await E2EAuthHelper.TryLoginAsync(client, cookies, context.BaseUrl, E2EAuthHelper.AdminUser,
                        E2EAuthHelper.AdminPassword, sendAntiforgery: false)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var bad = await E2EAuthHelper.TryLoginAsync(client, cookies, context.BaseUrl, E2EAuthHelper.AdminUser, "wrong-password-1");
                    bad.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    (await bad.Content.ReadAsStringAsync()).Should().NotContain("wrong-password-1");

                    await E2EAuthHelper.LoginAsync(client, cookies, context.BaseUrl);
                    string xsrf = E2EAuthHelper.GetXsrf(cookies, context.BaseUrl);
                    client.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");

                    var authCookie = cookies.GetAllCookies()["fakesmtp.auth"];
                    authCookie.Should().NotBeNull();
                    authCookie.HttpOnly.Should().BeTrue();

                    (await client.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await client.GetAsync("api/v1/swagger.json")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await client.GetStringAsync("api/account/me")).Should().Contain("\"isAdministrator\":true");

                    // CSRF: żądanie zmieniające stan z samym cookie (bez nagłówka) jest odrzucane.
                    (await client.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    // ADR-086 (upstream #2163): sending and importing are refused for a cookie session without the token,
                    // including the simple cross-site content types (text/html, message/rfc822).
                    var noTokenSend = new HttpRequestMessage(HttpMethod.Post, "api/messages/send?to=a@example.com&from=b@example.com&subject=x")
                    {
                        Content = new StringContent("<p>hi</p>", System.Text.Encoding.UTF8, "text/html"),
                    };
                    (await client.SendAsync(noTokenSend)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var noTokenRaw = new HttpRequestMessage(HttpMethod.Post, "api/messages/send/raw")
                    {
                        Content = new StringContent("From: b@example.com\r\nTo: a@example.com\r\n\r\nhi", System.Text.Encoding.UTF8, "message/rfc822"),
                    };
                    (await client.SendAsync(noTokenRaw)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var noTokenImport = new HttpRequestMessage(HttpMethod.Put, "api/messages")
                    {
                        Content = new StringContent("From: b@example.com\r\nTo: a@example.com\r\n\r\nhi", System.Text.Encoding.UTF8, "message/rfc822"),
                    };
                    (await client.SendAsync(noTokenImport)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var noTokenReply = new HttpRequestMessage(HttpMethod.Post, "api/messages/" + Guid.NewGuid() + "/reply")
                    {
                        Content = new StringContent("<p>hi</p>", System.Text.Encoding.UTF8, "text/html"), // the endpoint consumes text/html or multipart only; JSON would be a 415 before the CSRF check
                    };
                    (await client.SendAsync(noTokenReply)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var withToken = new HttpRequestMessage(HttpMethod.Delete, "api/messages/*");
                    withToken.Headers.Add("X-XSRF-TOKEN", xsrf);
                    (await client.SendAsync(withToken)).StatusCode.Should().Be(HttpStatusCode.OK);

                    // SignalR z cookie sesji działa.
                    var hub = new HubConnectionBuilder()
                        .WithUrl(E2EAuthHelper.Combine(context.BaseUrl, "hubs/notifications"), o => o.Cookies = cookies)
                        .Build();
                    await hub.StartAsync();
                    hub.State.Should().Be(HubConnectionState.Connected);
                    await hub.DisposeAsync();

                    // O8 (ADR-038): druga, niezależna sesja tego samego konta i kopia cookie pierwszej sesji.
                    using var other = NewClient(context.BaseUrl, out var otherCookies);
                    await E2EAuthHelper.LoginAsync(other, otherCookies, context.BaseUrl);
                    string copiedAuthCookie = cookies.GetAllCookies()["fakesmtp.auth"].Value;

                    var logout = new HttpRequestMessage(HttpMethod.Post, "api/account/logout");
                    logout.Headers.Add("X-XSRF-TOKEN", E2EAuthHelper.GetXsrf(cookies, context.BaseUrl));
                    (await client.SendAsync(logout)).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await client.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                    // Kopia cookie sprzed wylogowania nie działa (sesja unieważniona po stronie serwera)...
                    using var replay = NewClient(context.BaseUrl, out var replayCookies);
                    replayCookies.Add(E2EAuthHelper.Combine(context.BaseUrl, ""), new Cookie("fakesmtp.auth", copiedAuthCookie));
                    (await replay.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    // ...a druga sesja tego samego konta działa dalej.
                    (await other.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await client.GetAsync("setup")).StatusCode.Should().Be(HttpStatusCode.NotFound);
                }).GetAwaiter().GetResult();
            });
        }

        [Fact]
        public void RepeatedFailedLogins_LockAccount_EvenForCorrectPassword()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    using var client = NewClient(context.BaseUrl, out var cookies);
                    await E2EAuthHelper.EnsureAdminAsync(client, context.BaseUrl);

                    for (int i = 0; i < 5; i++)
                    {
                        (await E2EAuthHelper.TryLoginAsync(client, cookies, context.BaseUrl, E2EAuthHelper.AdminUser, "bad-password-" + i))
                            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    }

                    var locked = await E2EAuthHelper.TryLoginAsync(client, cookies, context.BaseUrl, E2EAuthHelper.AdminUser,
                        E2EAuthHelper.AdminPassword);
                    locked.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "konto zablokowane po 5 nieudanych próbach");
                    (await client.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                }).GetAwaiter().GetResult();
            });
        }
    }
}
