using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Security;
using MimeKit;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// ADR-049 na prawdziwym procesie: surowy EML i własne nagłówki w API wysyłki (token API administratora,
    /// reguły relay administratora, bez obejścia blokady), import .eml do wybranego folderu oraz hurtowe
    /// usuwanie w zakresie ACL użytkownika z uprawnieniem nadanym przez administratora.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_SendImportBulk : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_SendImportBulk(ITestOutputHelper output) : base(output)
        {
        }

        private static async Task<HttpClient> TokenClient(HttpClient session, Uri baseUrl)
        {
            var created = await session.PostAsJsonAsync("api/account/tokens", new { name = "e2e adr-049", expiresInDays = 1 });
            created.StatusCode.Should().Be(HttpStatusCode.OK);
            string token = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("value").GetString();
            var api = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = E2EAuthHelper.Combine(baseUrl, "") };
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return api;
        }

        private static async Task<HttpClient> CreateUserSession(HttpClient admin, Uri baseUrl, string name, bool canDelete, params string[] recipientRules)
        {
            var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = name, role = "User", password = Temp, confirmPassword = Temp });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
            Guid id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
            (await admin.PutAsJsonAsync($"api/admin/users/{id}", new { canDeleteMessages = canDelete })).StatusCode.Should().Be(HttpStatusCode.OK);
            if (recipientRules.Length > 0)
            {
                await E2EAuthHelper.SetRecipientRulesAsync(admin, id, recipientRules);
            }

            async Task<(HttpClient, CookieContainer)> Login(string password)
            {
                var cookies = new CookieContainer();
                var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false }) { BaseAddress = E2EAuthHelper.Combine(baseUrl, "") };
                await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, name, password);
                return (client, cookies);
            }

            var (first, _) = await Login(Temp);
            (await first.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return (await Login(Own)).Item1;
        }

        private static HttpContent Eml(string text)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n")));
            content.Headers.ContentType = new MediaTypeHeaderValue("message/rfc822");
            return content;
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            for (int i = 0; i < 100 && !condition(); i++)
            {
                await Task.Delay(100);
            }

            condition().Should().BeTrue(what);
        }

        [Fact]
        public void RawEmlAndCustomHeaders_GoOnlyThroughAdminRelayRules()
        {
            using var fakeRelay = new FakeSmtpRelayServer();
            var options = new E2ETestOptions();
            options.EnvironmentVariables["RelayOptions__Enabled"] = "true";
            options.EnvironmentVariables["RelayOptions__SmtpServer"] = "127.0.0.1";
            options.EnvironmentVariables["RelayOptions__SmtpPort"] = fakeRelay.Port.ToString();
            options.EnvironmentVariables["RelayOptions__TlsMode"] = "None";

            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    using var api = await TokenClient(admin, context.BaseUrl);

                    const string raw = "From: QA <qa@allowed.test>\nTo: dev@external.test\nSubject: raw e2e\nX-Test-Run: raw-42\n\nraw body\n";

                    // Relay włączony, ale bez reguł: blokada domyślna obejmuje też surowy EML.
                    var noRules = await api.PostAsync("api/messages/send/raw", Eml(raw));
                    noRules.StatusCode.Should().Be(HttpStatusCode.Conflict, await noRules.Content.ReadAsStringAsync());
                    fakeRelay.Connections.Should().Be(0);

                    (await admin.PutAsJsonAsync("api/admin/relay-rules", new
                    {
                        rules = new[]
                        {
                            new { name = "qa", action = "FORWARD", scope = "MANUAL", conditions = new[] { new { type = "SENDER_DOMAIN", value = "allowed.test" } } },
                        },
                    })).StatusCode.Should().Be(HttpStatusCode.OK);

                    // Dozwolony nadawca: wiadomość wychodzi bez zmian (własny nagłówek zachowany).
                    var ok = await api.PostAsync("api/messages/send/raw", Eml(raw));
                    ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
                    await WaitFor(() => fakeRelay.Messages.Count == 1, "surowy EML dotarł do relay");
                    fakeRelay.Messages.Single().Should().Contain("X-Test-Run: raw-42").And.Contain("raw body");
                    fakeRelay.MailFrom.Single().Should().Be("qa@allowed.test");

                    // Koperta dozwolona, ale nagłówek From z innej domeny: blokada (bez obejścia reguł nagłówkiem).
                    var spoofed = await api.PostAsync("api/messages/send/raw?from=qa@allowed.test", Eml(raw.Replace("qa@allowed.test", "ceo@bank.test")));
                    spoofed.StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await spoofed.Content.ReadAsStringAsync()).Should().Contain("Blocked by relay rules");

                    // Własne nagłówki w zwykłej wysyłce: dozwolony trafia do wiadomości, zastrzeżony = 400.
                    var withHeader = await api.PostAsync(
                        "api/messages/send?from=qa@allowed.test&to=dev@external.test&subject=hdr&deliverToAll=false&header=" + Uri.EscapeDataString("X-Test-Run: hdr-7"),
                        new StringContent("<p>hdr</p>", Encoding.UTF8, "text/html"));
                    withHeader.StatusCode.Should().Be(HttpStatusCode.OK, await withHeader.Content.ReadAsStringAsync());
                    await WaitFor(() => fakeRelay.Messages.Count == 2, "wiadomość z własnym nagłówkiem dotarła do relay");
                    fakeRelay.Messages.Last().Should().Contain("X-Test-Run: hdr-7");

                    var reserved = await api.PostAsync(
                        "api/messages/send?from=qa@allowed.test&to=dev@external.test&subject=hdr&deliverToAll=false&header=" + Uri.EscapeDataString("From: ceo@bank.test"),
                        new StringContent("<p>hdr</p>", Encoding.UTF8, "text/html"));
                    reserved.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    fakeRelay.Messages.Count.Should().Be(2);

                    // Użytkownik bez roli administratora: brak wysyłki także tokenem.
                    using var user = await CreateUserSession(admin, context.BaseUrl, "sender-user", canDelete: false);
                    using var userApi = await TokenClient(user, context.BaseUrl);
                    (await userApi.PostAsync("api/messages/send/raw", Eml(raw))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                    string audit = await admin.GetStringAsync("api/admin/audit?pageSize=200");
                    audit.Should().Contain("\"raw\"");
                }).GetAwaiter().GetResult();
            }, options);
        }

        [Fact]
        public void ImportToFolder_AndBulkDelete_RespectAcl()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                    // Import do Sent i błąd dla nieistniejącego folderu.
                    var imported = await admin.PutAsync("api/messages?mailboxName=Default&folderName=Sent",
                        Eml("From: me@lab.test\nTo: partner@lab.test\nSubject: imported-sent\n\nbody\n"));
                    imported.StatusCode.Should().Be(HttpStatusCode.OK, await imported.Content.ReadAsStringAsync());
                    var sent = JsonDocument.Parse(await admin.GetStringAsync("api/messages?folderName=Sent&pageSize=50")).RootElement.GetProperty("results");
                    sent.EnumerateArray().Select(r => r.GetProperty("subject").GetString()).Should().Contain("imported-sent");
                    var inbox = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("results");
                    inbox.EnumerateArray().Select(r => r.GetProperty("subject").GetString()).Should().NotContain("imported-sent");
                    (await admin.PutAsync("api/messages?mailboxName=Default&folderName=NoSuchFolder", Eml("From: a@b.test\nTo: c@d.test\nSubject: x\n\nb\n")))
                        .StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    // Trzy wiadomości przez SMTP: dwie dla alice, jedna dla bob.
                    foreach (var (to, subject) in new[] { ("alice@lab.test", "a1"), ("alice@lab.test", "a2"), ("bob@lab.test", "b1") })
                    {
                        using var smtp = CreateSmtpClientWithLogging();
                        smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
                        smtp.CheckCertificateRevocation = false;
                        var message = new MimeMessage();
                        message.From.Add(MailboxAddress.Parse("app@lab.test"));
                        message.To.Add(MailboxAddress.Parse(to));
                        message.Subject = subject;
                        message.Body = new TextPart("plain") { Text = subject };
                        smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
                        smtp.Send(new MailKit.SendRequest(message));
                        smtp.Disconnect(true);
                    }

                    Dictionary<string, Guid> all = new();
                    for (int i = 0; i < 50 && all.Count < 3; i++)
                    {
                        all = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("results")
                            .EnumerateArray().ToDictionary(r => r.GetProperty("subject").GetString(), r => r.GetProperty("id").GetGuid());
                        await Task.Delay(100);
                    }

                    all.Keys.Should().Contain(new[] { "a1", "a2", "b1" });

                    // Bez uprawnienia do usuwania: 403. Z uprawnieniem: usuwa tylko swoje, cudze = notFound.
                    using var reader = await CreateUserSession(admin, context.BaseUrl, "reader", canDelete: false, "alice@lab.test");
                    (await reader.PostAsJsonAsync("api/messages/bulk/delete", new { ids = new[] { all["a1"] } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                    using var alice = await CreateUserSession(admin, context.BaseUrl, "alice", canDelete: true, "alice@lab.test");
                    var deleted = await alice.PostAsJsonAsync("api/messages/bulk/delete", new { ids = new[] { all["a1"], all["a2"], all["b1"] } });
                    deleted.StatusCode.Should().Be(HttpStatusCode.OK);
                    var result = JsonDocument.Parse(await deleted.Content.ReadAsStringAsync()).RootElement;
                    result.GetProperty("deleted").EnumerateArray().Select(e => e.GetGuid()).Should().BeEquivalentTo(new[] { all["a1"], all["a2"] });
                    result.GetProperty("notFound").EnumerateArray().Select(e => e.GetGuid()).Should().Equal(all["b1"]);

                    var left = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("results")
                        .EnumerateArray().Select(r => r.GetProperty("subject").GetString()).ToList();
                    left.Should().Contain("b1").And.NotContain("a1").And.NotContain("a2");

                    // Relay hurtowy tylko dla administratora.
                    (await alice.PostAsJsonAsync("api/messages/bulk/relay", new { ids = new[] { all["b1"] } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    var relay = await admin.PostAsJsonAsync("api/messages/bulk/relay", new { ids = new[] { all["b1"] } });
                    relay.StatusCode.Should().Be(HttpStatusCode.OK);
                    JsonDocument.Parse(await relay.Content.ReadAsStringAsync()).RootElement.GetProperty("results")[0].GetProperty("status").GetString()
                        .Should().Be("blocked", "relay jest domyślnie wyłączony");
                }).GetAwaiter().GetResult();
            });
        }
    }
}
