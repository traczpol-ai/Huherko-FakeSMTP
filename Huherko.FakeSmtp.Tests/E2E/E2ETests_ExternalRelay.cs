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
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 10b (ADR-012, ADR-028) na prawdziwym procesie z udawanym zewnętrznym serwerem SMTP: przy skonfigurowanym
    /// relay (serwer, auto-relay) bez zgody administratora nic do niego nie dociera (auto-relay, Relay, Reply, Compose),
    /// administrator dostaje 409 z czytelnym błędem, User nie może włączyć relay ani wysłać (403). Kontrola pozytywna:
    /// po włączeniu przez administratora w ustawieniach te same ścieżki dostarczają do serwera, po wyłączeniu znów nic.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_ExternalRelay : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Szare-2026";
        private const string Own = "Wlasne-Haslo-Pomaranczowe-Nowe4";
        private const string AutoRecipient = "auto@relay.test";

        public E2ETests_ExternalRelay(ITestOutputHelper output) : base(output)
        {
        }

        private void SendSmtp(E2ETestContext context, string subject, string to)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
        }

        private static async Task<Guid> WaitForMessage(HttpClient admin, string subject)
        {
            for (int i = 0; i < 100; i++)
            {
                var results = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=100")).RootElement.GetProperty("results");
                var found = results.EnumerateArray().FirstOrDefault(r => r.GetProperty("subject").GetString() == subject);
                if (found.ValueKind != JsonValueKind.Undefined)
                {
                    return found.GetProperty("id").GetGuid();
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("Message not received: " + subject);
        }

        private static async Task WaitUntil(Func<Task<bool>> condition, string because)
        {
            for (int i = 0; i < 300; i++)
            {
                if (await condition()) return;
                await Task.Delay(100);
            }

            throw new TimeoutException(because);
        }

        private static Task<HttpResponseMessage> PostHtml(HttpClient client, string url) =>
            client.PostAsync(url, new StringContent("<p>hello</p>", Encoding.UTF8, "text/html"));

        private static async Task<HttpResponseMessage> SetRelayEnabled(HttpClient client, bool enabled)
        {
            var server = JsonNode.Parse(await client.GetStringAsync("api/server"))!.AsObject();
            server["relayEnabled"] = enabled;
            return await client.PostAsync("api/server", new StringContent(server.ToJsonString(), Encoding.UTF8, "application/json"));
        }

        private static async Task<JsonElement> GetServer(HttpClient client) =>
            JsonDocument.Parse(await client.GetStringAsync("api/server")).RootElement;

        private static async Task ShouldBeDisabledConflict(HttpResponseMessage response)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("External relay and delivery are disabled").And.Contain("Settings > Message Relay");
        }

        private static async Task ShouldBeBlockedByRules(HttpResponseMessage response)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("Blocked by relay rules").And.Contain("Relay rules");
        }

        [Fact]
        public void ExternalRelay_IsBlockedUntilAdministratorEnablesIt()
        {
            using var fakeRelay = new FakeSmtpRelayServer();
            string settingsDir = Path.Combine(Path.GetTempPath(), "fakesmtp-e2e-relay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(settingsDir);
            // Plik ustawień istnieje od startu, żeby obserwator pliku konfiguracji śledził jego zmiany.
            File.WriteAllText(Path.Combine(settingsDir, "appsettings.json"), "{}");

            var options = new E2ETestOptions { UserSettingsDir = settingsDir };
            options.EnvironmentVariables["RelayOptions__SmtpServer"] = "127.0.0.1";
            options.EnvironmentVariables["RelayOptions__SmtpPort"] = fakeRelay.Port.ToString();
            options.EnvironmentVariables["RelayOptions__TlsMode"] = "None";
            options.EnvironmentVariables["RelayOptions__AutomaticEmails__0"] = AutoRecipient;

            try
            {
                RunE2ETest(context =>
                {
                    Task.Run(async () =>
                    {
                        var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                        // Stan domyślny: serwer relay skonfigurowany, ale bez zgody administratora.
                        var server = await GetServer(admin);
                        server.GetProperty("relayEnabled").GetBoolean().Should().BeFalse();
                        server.GetProperty("relayExternalDeliveryAllowed").GetBoolean().Should().BeFalse();
                        server.GetProperty("relaySmtpServer").GetString().Should().Be("127.0.0.1");
                        server.GetProperty("maxMessageSize").GetInt64().Should().Be(50L * 1024 * 1024);
                        server.GetProperty("settingsAreEditable").GetBoolean().Should().BeTrue();

                        // Auto-relay: wiadomość zapisana (po próbie relay w ProcessMessage), relay nie dostał połączenia.
                        SendSmtp(context, "auto-disabled", AutoRecipient);
                        Guid disabledId = await WaitForMessage(admin, "auto-disabled");
                        fakeRelay.Connections.Should().Be(0, "auto-relay nie może działać bez zgody administratora");
                        var disabledMessage = JsonDocument.Parse(await admin.GetStringAsync($"api/messages/{disabledId}")).RootElement;
                        (disabledMessage.GetProperty("relayError").GetString() ?? "").Should().BeEmpty();

                        // Administrator: jasny błąd 409 na Relay, Reply i Compose.
                        await ShouldBeDisabledConflict(await admin.PostAsJsonAsync($"api/messages/{disabledId}/relay",
                            new { overrideRecipientAddresses = new[] { "manual@external.test" } }));
                        await ShouldBeDisabledConflict(await PostHtml(admin,
                            $"api/messages/{disabledId}/reply?to=reply@external.test&from=admin@example.com&subject=Re"));
                        await ShouldBeDisabledConflict(await PostHtml(admin,
                            "api/messages/send?to=compose@external.test&from=admin@example.com&subject=Compose"));
                        fakeRelay.Connections.Should().Be(0);

                        // User: nie włączy relay, nie wyśle, nie widzi konfiguracji relay.
                        var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = "carol", role = "User", password = Temp, confirmPassword = Temp });
                        created.StatusCode.Should().Be(HttpStatusCode.Created);
                        var (carol, carolCookies) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl, "carol", Temp);
                        (await carol.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                            .StatusCode.Should().Be(HttpStatusCode.OK);
                        (carol, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl, "carol", Own);
                        (await SetRelayEnabled(carol, true)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await carol.PostAsJsonAsync($"api/messages/{disabledId}/relay", new { overrideRecipientAddresses = new[] { "x@external.test" } }))
                            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await PostHtml(carol, $"api/messages/{disabledId}/reply?to=x@external.test&from=c@example.com&subject=Re"))
                            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await PostHtml(carol, "api/messages/send?to=x@external.test&from=c@example.com&subject=S"))
                            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        var carolServer = await GetServer(carol);
                        carolServer.GetProperty("relaySmtpServer").ValueKind.Should().Be(JsonValueKind.Null);
                        (await GetServer(admin)).GetProperty("relayEnabled").GetBoolean().Should().BeFalse("User nie zmienił stanu");

                        // Administrator świadomie włącza relay w ustawieniach: działa bez restartu.
                        (await SetRelayEnabled(admin, true)).StatusCode.Should().Be(HttpStatusCode.OK);
                        await WaitUntil(async () => (await GetServer(admin)).GetProperty("relayExternalDeliveryAllowed").GetBoolean(),
                            "relay powinien być włączony po zapisie ustawień");

                        // ADR-048: zgoda bez reguł administratora nadal niczego nie wysyła (brak reguł domyślnych),
                        // mimo ustawionego dawnego AutomaticEmails.
                        await ShouldBeBlockedByRules(await admin.PostAsJsonAsync($"api/messages/{disabledId}/relay",
                            new { overrideRecipientAddresses = new[] { "manual@external.test" } }));
                        await ShouldBeBlockedByRules(await PostHtml(admin,
                            "api/messages/send?to=compose@external.test&from=admin@example.com&subject=Compose"));
                        SendSmtp(context, "auto-no-rules", AutoRecipient);
                        await WaitForMessage(admin, "auto-no-rules");
                        fakeRelay.Connections.Should().Be(0, "bez reguł nic nie wychodzi");
                        (await carol.GetAsync("api/admin/relay-rules")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await carol.PutAsJsonAsync("api/admin/relay-rules", new { rules = Array.Empty<object>() }))
                            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

                        var rulesResponse = await admin.PutAsJsonAsync("api/admin/relay-rules", new
                        {
                            rules = new object[]
                            {
                                new { name = "auto", action = "FORWARD", scope = "AUTOMATIC", conditions = new[] { new { type = "RECIPIENT_EMAIL", value = AutoRecipient } } },
                                new { name = "manual", action = "FORWARD", scope = "MANUAL", conditions = new[] { new { type = "RECIPIENT_DOMAIN", value = "external.test" } } },
                            },
                        });
                        rulesResponse.StatusCode.Should().Be(HttpStatusCode.OK, await rulesResponse.Content.ReadAsStringAsync());

                        await ShouldBeBlockedByRules(await admin.PostAsJsonAsync($"api/messages/{disabledId}/relay",
                            new { overrideRecipientAddresses = new[] { "manual@other.test" } }));
                        fakeRelay.Connections.Should().Be(0, "adres spoza reguł nie wychodzi");
                        (await admin.PostAsJsonAsync($"api/messages/{disabledId}/relay", new { overrideRecipientAddresses = new[] { "manual@external.test" } }))
                            .StatusCode.Should().Be(HttpStatusCode.OK);
                        (await PostHtml(admin, "api/messages/send?to=compose@external.test&from=admin@example.com&subject=Compose"))
                            .StatusCode.Should().Be(HttpStatusCode.OK);
                        SendSmtp(context, "auto-enabled", AutoRecipient);
                        await WaitForMessage(admin, "auto-enabled");
                        await WaitUntil(() => Task.FromResult(fakeRelay.Recipients.Count >= 3), "relay powinien dostać 3 wiadomości");
                        fakeRelay.Recipients.Should().BeEquivalentTo(new[] { "manual@external.test", "compose@external.test", AutoRecipient });

                        // Wyłączenie: znowu nic nie wychodzi.
                        (await SetRelayEnabled(admin, false)).StatusCode.Should().Be(HttpStatusCode.OK);
                        await WaitUntil(async () => !(await GetServer(admin)).GetProperty("relayEnabled").GetBoolean(),
                            "relay powinien być wyłączony po zapisie ustawień");
                        int connectionsBefore = fakeRelay.Connections;
                        SendSmtp(context, "auto-disabled-again", AutoRecipient);
                        Guid againId = await WaitForMessage(admin, "auto-disabled-again");
                        await ShouldBeDisabledConflict(await admin.PostAsJsonAsync($"api/messages/{againId}/relay",
                            new { overrideRecipientAddresses = new[] { "manual@external.test" } }));
                        fakeRelay.Connections.Should().Be(connectionsBefore);
                    }).Wait();
                }, options);
            }
            finally
            {
                try { Directory.Delete(settingsDir, true); } catch { }
            }
        }
    }
}
