using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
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
    /// ADR-048 na prawdziwym procesie z udawanym zewnętrznym serwerem SMTP: przy włączonym relay o tym, co wychodzi,
    /// decydują wyłącznie reguły administratora (adres/domena nadawcy i odbiorcy, IP i nazwa serwera wysyłającego,
    /// serwer pośredni z nagłówków Received), pierwsza pasująca reguła wygrywa, a bez pasującej reguły nic nie wychodzi.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_RelayRules : E2ETests
    {
        public E2ETests_RelayRules(ITestOutputHelper output) : base(output)
        {
        }

        private void SendSmtp(E2ETestContext context, string subject, string from, string[] to, string ehlo = null, string received = null)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            if (ehlo != null)
            {
                smtp.LocalDomain = ehlo;
            }

            var message = new MimeMessage();
            if (received != null)
            {
                message.Headers.Add("Received", received);
            }

            message.From.Add(MailboxAddress.Parse(from));
            foreach (string t in to)
            {
                message.To.Add(MailboxAddress.Parse(t));
            }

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

        private static object Rule(string name, string action, string scope, object[] conditions, string[] redirectTo = null,
            string targetHost = null, int? targetPort = null, string targetTlsMode = null) =>
            new { name, action, scope, redirectTo, targetHost, targetPort, targetTlsMode, conditions };

        private static object Cond(string type, string value) => new { type, value };

        [Fact]
        public void RelayRules_DecideWhatLeaves_AndNothingLeavesWithoutMatchingRule()
        {
            using var fakeRelay = new FakeSmtpRelayServer();
            using var ownServer = new FakeSmtpRelayServer();
            var options = new E2ETestOptions();
            options.EnvironmentVariables["RelayOptions__Enabled"] = "true";

            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                    // Relay włączony, lista reguł pusta: nic nie wychodzi.
                    var initial = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                    initial.GetProperty("relayEnabled").GetBoolean().Should().BeTrue();
                    initial.GetProperty("rules").GetArrayLength().Should().Be(0, "brak reguł domyślnych");
                    SendSmtp(context, "no-rules", "x@lab.test", new[] { "a@customer.test" });
                    await WaitForMessage(admin, "no-rules");
                    fakeRelay.Connections.Should().Be(0);

                    // Walidacja: zły adres IP i reguła bez warunków = 400 z nazwą pola, nic nie zapisane.
                    var invalid = await admin.PutAsJsonAsync("api/admin/relay-rules", new
                    {
                        rules = new[]
                        {
                            Rule("bad ip", "FORWARD", "AUTOMATIC", new[] { Cond("SOURCE_IP", "300.1.1.1") }),
                            Rule("empty", "FORWARD", "AUTOMATIC", Array.Empty<object>()),
                        },
                    });
                    invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    string invalidBody = await invalid.Content.ReadAsStringAsync();
                    invalidBody.Should().Contain("rules[0].conditions[0].value").And.Contain("rules[1].conditions");

                    var saved = await admin.PutAsJsonAsync("api/admin/relay-rules", new
                    {
                        expectedVersion = initial.GetProperty("version").GetString(),
                        rules = new[]
                        {
                            Rule("block ceo", "BLOCK", "AUTOMATIC", new[] { Cond("RECIPIENT_EMAIL", "CEO@Customer.test") }),
                            Rule("lab from loopback", "FORWARD", "AUTOMATIC", new[] { Cond("SOURCE_IP", "127.0.0.0/8"), Cond("SENDER_DOMAIN", "lab.test") },
                                targetHost: "127.0.0.1", targetPort: fakeRelay.Port, targetTlsMode: "None"),
                            Rule("helo redirect", "REDIRECT", "AUTOMATIC", new[] { Cond("SOURCE_HOST", "*.helo.test") }, new[] { "qa@team.test" },
                                targetHost: "127.0.0.1", targetPort: fakeRelay.Port, targetTlsMode: "None"),
                            Rule("partner mx", "FORWARD", "AUTOMATIC", new[] { Cond("RELAY_HOST", "mx.partner.test") },
                                targetHost: "127.0.0.1", targetPort: fakeRelay.Port, targetTlsMode: "None"),
                            Rule("own server", "FORWARD", "AUTOMATIC", new[] { Cond("SENDER_EMAIL", "own@direct.test") },
                                targetHost: "127.0.0.1", targetPort: ownServer.Port, targetTlsMode: "None"),
                        },
                    });
                    string savedBody = await saved.Content.ReadAsStringAsync();
                    saved.StatusCode.Should().Be(HttpStatusCode.OK, savedBody);
                    var savedView = JsonDocument.Parse(savedBody).RootElement;
                    savedView.GetProperty("rules")[0].GetProperty("conditions")[0].GetProperty("value").GetString().Should().Be("ceo@customer.test");

                    // Stara wersja = 409 (cudza zmiana nie jest nadpisywana).
                    (await admin.PutAsJsonAsync("api/admin/relay-rules", new { expectedVersion = initial.GetProperty("version").GetString(), rules = Array.Empty<object>() }))
                        .StatusCode.Should().Be(HttpStatusCode.Conflict);

                    // a: domena nadawcy + IP serwera; ceo@ zablokowany regułą wyżej.
                    SendSmtp(context, "lab", "x@lab.test", new[] { "a@customer.test", "ceo@customer.test" });
                    await WaitForMessage(admin, "lab");
                    // b: nazwa serwera z EHLO -> przekierowanie.
                    SendSmtp(context, "helo", "x@other.test", new[] { "b@customer.test" }, ehlo: "host1.helo.test");
                    await WaitForMessage(admin, "helo");
                    // c: serwer pośredni z nagłówka Received.
                    SendSmtp(context, "partner", "x@other.test", new[] { "c@customer.test" },
                        received: "from mx.partner.test (mx.partner.test [203.0.113.5]) by gw.local with ESMTP; Sun, 6 Dec 2026 10:00:00 +0000");
                    await WaitForMessage(admin, "partner");
                    // d: nic nie pasuje.
                    SendSmtp(context, "nothing", "x@other.test", new[] { "d@customer.test" });
                    Guid nothingId = await WaitForMessage(admin, "nothing");

                    // e: reguła z własnym serwerem docelowym (IP + port) omija serwer z ustawień.
                    SendSmtp(context, "own", "own@direct.test", new[] { "e@customer.test" });
                    await WaitForMessage(admin, "own");

                    // Relay runs in the background after the message is stored: wait for the deliveries.
                    for (int i = 0; i < 100 && (fakeRelay.Recipients.Count < 3 || ownServer.Recipients.Count < 1); i++)
                    {
                        await Task.Delay(100);
                    }

                    fakeRelay.Recipients.Should().BeEquivalentTo(new[] { "a@customer.test", "qa@team.test", "c@customer.test" });
                    ownServer.Recipients.Should().BeEquivalentTo(new[] { "e@customer.test" });

                    // Test reguł bez wysyłki: wiadomość z bazy i dane wpisane ręcznie.
                    var test = await admin.PostAsJsonAsync("api/admin/relay-rules/test", new { messageId = nothingId });
                    test.StatusCode.Should().Be(HttpStatusCode.OK);
                    var decision = JsonDocument.Parse(await test.Content.ReadAsStringAsync()).RootElement.GetProperty("decisions")[0];
                    decision.GetProperty("action").GetString().Should().Be("NO_MATCH");

                    var manualTest = await admin.PostAsJsonAsync("api/admin/relay-rules/test", new
                    {
                        sender = "someone@other.test",
                        recipients = new[] { "z@customer.test" },
                        receivedHeaders = "Received: from edge (mx.partner.test [198.51.100.7]) by mx.local; Sun, 6 Dec 2026 10:00:00 +0000",
                    });
                    string manualBody = await manualTest.Content.ReadAsStringAsync();
                    manualTest.StatusCode.Should().Be(HttpStatusCode.OK, manualBody);
                    var manualDecision = JsonDocument.Parse(manualBody).RootElement.GetProperty("decisions")[0];
                    manualDecision.GetProperty("ruleIndex").GetInt32().Should().Be(3);
                    manualDecision.GetProperty("action").GetString().Should().Be("FORWARD");

                    // Reguły automatyczne nie otwierają ręcznej wysyłki.
                    var relay = await admin.PostAsJsonAsync($"api/messages/{nothingId}/relay", new { overrideRecipientAddresses = new[] { "a@customer.test" } });
                    relay.StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await relay.Content.ReadAsStringAsync()).Should().Contain("Blocked by relay rules");

                    // Usunięcie wszystkich reguł: znowu nic nie wychodzi.
                    var current = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                    (await admin.PutAsJsonAsync("api/admin/relay-rules", new { expectedVersion = current.GetProperty("version").GetString(), rules = Array.Empty<object>() }))
                        .StatusCode.Should().Be(HttpStatusCode.OK);
                    int before = fakeRelay.Connections;
                    SendSmtp(context, "lab-again", "x@lab.test", new[] { "a@customer.test" });
                    await WaitForMessage(admin, "lab-again");
                    fakeRelay.Connections.Should().Be(before);

                    // Audyt zapisu reguł.
                    string audit = await admin.GetStringAsync("api/admin/audit?pageSize=50");
                    audit.Should().Contain("settings.relay.rules_replaced");
                }).Wait();
            }, options);
        }
    }
}
