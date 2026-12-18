using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Security;
using MimeKit;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 14 (ADR-033, ADR-034) na prawdziwym procesie: logowania (udane i nieudane), bootstrap, konto, ustawienia
    /// z sekretem relay, usunięcie wiadomości i eksport trafiają do audit logu bez haseł; User nie ma dostępu do audytu
    /// ani diagnostyki; walidacja retencji audytu; diagnostyka i ręczny przebieg retencji.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_AuditAndRetention : E2ETests
    {
        private const string BobTemp = "Tymczasowe-Haslo-Audyt-2026";
        private const string RelaySecret = "E2E-Relay-Secret-Value-7";
        private const string WrongPassword = "Zle-Haslo-Administratora-1";

        public E2ETests_AuditAndRetention(ITestOutputHelper output) : base(output)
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

        private void Send(E2ETestContext context, string subject)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse("someone@example.com"));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
        }

        private static async Task<Guid> WaitForMessage(HttpClient client, string subject)
        {
            for (int i = 0; i < 100; i++)
            {
                var json = JsonDocument.Parse(await client.GetStringAsync("api/messages?pageSize=50")).RootElement;
                var found = json.GetProperty("results").EnumerateArray().FirstOrDefault(r => r.GetProperty("subject").GetString() == subject);
                if (found.ValueKind == JsonValueKind.Object)
                {
                    return found.GetProperty("id").GetGuid();
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("Message not received: " + subject);
        }

        private static async Task<HttpResponseMessage> SaveSettings(HttpClient client, Action<JsonObject> change)
        {
            var server = JsonNode.Parse(await client.GetStringAsync("api/server"))!.AsObject();
            change(server);
            return await client.PostAsync("api/server", new StringContent(server.ToJsonString(), Encoding.UTF8, "application/json"));
        }

        private static async Task<JsonElement[]> Audit(HttpClient admin, string query = "")
        {
            var json = JsonDocument.Parse(await admin.GetStringAsync("api/admin/audit?pageSize=200" + query)).RootElement;
            return json.GetProperty("items").EnumerateArray().ToArray();
        }

        [Fact]
        public void SecurityEventsAreAudited_WithoutSecrets_AndOnlyAdministratorsCanReadThem()
        {
            string settingsDir = Path.Combine(Path.GetTempPath(), "fakesmtp-e2e-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(settingsDir);
            File.WriteAllText(Path.Combine(settingsDir, "appsettings.json"), "{}");

            try
            {
                RunE2ETest(context =>
                {
                    Task.Run(async () =>
                    {
                        var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                        // Nieudane logowanie (złe hasło) z osobnego klienta.
                        var stranger = NewClient(context.BaseUrl, out var strangerCookies);
                        (await E2EAuthHelper.TryLoginAsync(stranger, strangerCookies, context.BaseUrl, E2EAuthHelper.AdminUser, WrongPassword))
                            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                        // Konto użytkownika i jego dostęp do audytu/diagnostyki.
                        var created = await admin.PostAsJsonAsync("api/admin/users", new
                        {
                            userName = "auditbob", role = "User", password = BobTemp, confirmPassword = BobTemp,
                        });
                        created.StatusCode.Should().Be(HttpStatusCode.Created);
                        var bob = NewClient(context.BaseUrl, out var bobCookies);
                        await E2EAuthHelper.LoginAsync(bob, bobCookies, context.BaseUrl, "auditbob", BobTemp);
                        foreach (string path in new[] { "api/admin/audit", "api/admin/audit/export", "api/admin/diagnostics" })
                        {
                            (await bob.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
                        }

                        (await bob.PostAsync("api/admin/diagnostics/retention/run", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                        Send(context, "audit-delete-me");
                        Guid id = await WaitForMessage(admin, "audit-delete-me");

                        // Ustawienia: retencja i sekret relay. Za krótka retencja audytu = 400 bez zapisu.
                        (await SaveSettings(admin, s => s["auditRetentionDays"] = 5)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
                        var saved = await SaveSettings(admin, s =>
                        {
                            s["messageRetentionDays"] = 7;
                            s["relayLogin"] = "relay-e2e";
                            s["relayPassword"] = RelaySecret;
                        });
                        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
                        // Plik ustawień jest przeładowywany asynchronicznie (IOptionsMonitor).
                        JsonElement server = default;
                        for (int i = 0; i < 100; i++)
                        {
                            server = JsonDocument.Parse(await admin.GetStringAsync("api/server")).RootElement;
                            if (server.GetProperty("messageRetentionDays").GetInt32() == 7) break;
                            await Task.Delay(100);
                        }

                        server.GetProperty("messageRetentionDays").GetInt32().Should().Be(7);
                        server.GetProperty("auditRetentionDays").GetInt32().Should().Be(365);
                        server.GetProperty("numberOfMessagesToKeep").GetInt32().Should().Be(0, "count limit is off by default (ADR-034)");

                        // Usunięcie wiadomości (wysłanej przed zapisem ustawień, bo zapis restartuje SMTP na nowym porcie).
                        (await admin.DeleteAsync($"api/messages/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);

                        var events = await Audit(admin);
                        string[] actions = events.Select(e => e.GetProperty("action").GetString()).ToArray();
                        actions.Should().Contain(new[]
                        {
                            "auth.bootstrap.admin_created", "auth.login.succeeded", "auth.login.failed", "user.created",
                            "settings.updated", "message.deleted",
                        });

                        var failed = events.First(e => e.GetProperty("action").GetString() == "auth.login.failed");
                        failed.GetProperty("targetName").GetString().Should().Be(E2EAuthHelper.AdminUser);
                        System.Net.IPAddress.IsLoopback(System.Net.IPAddress.Parse(failed.GetProperty("sourceIp").GetString())).Should().BeTrue(); // 127.0.0.1 or ::1 or ::ffff:127.0.0.1 depending on how localhost resolved
                        failed.GetProperty("channel").GetString().Should().Be("Web");

                        var settings = events.First(e => e.GetProperty("action").GetString() == "settings.updated");
                        string changes = settings.GetProperty("details").GetProperty("changes").ToString();
                        changes.Should().Contain("MessageRetentionDays: 0 → 7").And.Contain("RelayPassword: changed").And.Contain("RelayLogin: changed");
                        settings.GetProperty("actorName").GetString().Should().Be(E2EAuthHelper.AdminUser);

                        var deleted = events.First(e => e.GetProperty("action").GetString() == "message.deleted");
                        deleted.GetProperty("targetId").GetString().Should().Be(id.ToString());
                        deleted.GetProperty("targetName").GetString().Should().Be("audit-delete-me");

                        // Filtr i eksport CSV (eksport sam jest audytowany).
                        (await Audit(admin, "&outcome=Failure")).Should().OnlyContain(e => e.GetProperty("outcome").GetString() == "Failure");
                        (await admin.GetAsync("api/admin/audit?pageSize=5000")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
                        var csv = await admin.GetAsync("api/admin/audit/export?category=auth");
                        csv.StatusCode.Should().Be(HttpStatusCode.OK);
                        csv.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
                        string csvText = await csv.Content.ReadAsStringAsync();
                        csvText.Should().Contain("auth.login.failed");

                        // Żadne hasło ani sekret nie trafia do audytu (API i CSV).
                        string all = await admin.GetStringAsync("api/admin/audit?pageSize=200");
                        foreach (string secret in new[] { E2EAuthHelper.AdminPassword, BobTemp, RelaySecret, WrongPassword })
                        {
                            all.Should().NotContain(secret);
                            csvText.Should().NotContain(secret);
                        }

                        // Diagnostyka i ręczna retencja.
                        var diagnostics = JsonDocument.Parse(await admin.GetStringAsync("api/admin/diagnostics")).RootElement;
                        diagnostics.GetProperty("data").GetProperty("users").GetInt32().Should().Be(2);
                        diagnostics.GetProperty("retention").GetProperty("messageRetentionDays").GetInt32().Should().Be(7);
                        diagnostics.GetProperty("audit").GetProperty("events").GetInt32().Should().BeGreaterThan(5);
                        diagnostics.ToString().Should().NotContain(RelaySecret);
                        var run = await admin.PostAsync("api/admin/diagnostics/retention/run", null);
                        run.StatusCode.Should().Be(HttpStatusCode.OK);
                        JsonDocument.Parse(await run.Content.ReadAsStringAsync()).RootElement.GetProperty("trigger").GetString().Should().Be("manual");
                        var check = JsonDocument.Parse(await (await admin.PostAsync("api/admin/diagnostics/integrity-check", null)).Content.ReadAsStringAsync()).RootElement;
                        check.GetProperty("ok").GetBoolean().Should().BeTrue();
                        (await Audit(admin, "&action=audit.exported")).Should().HaveCount(1);
                    }).GetAwaiter().GetResult();
                }, new E2ETestOptions { UserSettingsDir = settingsDir });
            }
            finally
            {
                try
                {
                    Directory.Delete(settingsDir, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
