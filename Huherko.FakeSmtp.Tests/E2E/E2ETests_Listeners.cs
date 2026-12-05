using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Security;
using MimeKit;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 11a (GAP wym. 1, 32–34, ADR-030) na prawdziwym procesie: administrator dodaje drugi port SMTP przez API,
    /// poczta przychodzi na oba porty, reguła <c>SMTP_LISTENER</c> ogranicza użytkownika do drugiego listenera,
    /// konflikt z listenerem domyślnym i zajęty port są odrzucane bez zmian, zmiana portu przenosi nasłuch,
    /// nieudana zmiana zostawia działający stary port (rollback), usunięcie zamyka port. User nie ma dostępu do API.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_Listeners : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_Listeners(ITestOutputHelper output) : base(output)
        {
        }

        private void Send(int port, string subject)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse("someone@example.com"));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("127.0.0.1", port, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(message);
            smtp.Disconnect(true);
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static bool Accepts(int port)
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync(IPAddress.Loopback, port).Wait(TimeSpan.FromSeconds(3)) && client.Connected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static async Task<JsonElement> Json(HttpResponseMessage response) =>
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        private static async Task<string[]> Subjects(HttpClient client)
        {
            var json = JsonDocument.Parse(await client.GetStringAsync("api/messages?pageSize=50")).RootElement;
            return json.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s).ToArray();
        }

        [Fact]
        public void AdministratorAddsChangesAndRemovesSmtpListener_WithValidationAndRollback()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                    // Listener domyślny z ustawień: widoczny, działa, nie da się go zmienić przez API.
                    var list = JsonDocument.Parse(await admin.GetStringAsync("api/admin/listeners")).RootElement;
                    list.EnumerateArray().Select(l => l.GetProperty("protocol").GetString()).Should().BeEquivalentTo(new[] { "SMTP", "IMAP", "POP3" });
                    var def = list.EnumerateArray().Single(l => l.GetProperty("protocol").GetString() == "SMTP");
                    def.GetProperty("managedBySettings").GetBoolean().Should().BeTrue();
                    def.GetProperty("status").GetString().Should().Be("Running");
                    def.GetProperty("listeningEndpoints").EnumerateArray().Select(e => e.GetString())
                        .Should().Contain(e => e.EndsWith(":" + context.SmtpPortNumber));
                    Guid defaultId = def.GetProperty("id").GetGuid();
                    (await admin.PutAsJsonAsync($"api/admin/listeners/{defaultId}", new { name = "x", protocol = "SMTP", bindAddress = "127.0.0.1", port = FreePort() }))
                        .StatusCode.Should().Be(HttpStatusCode.Conflict);

                    // Walidacja: konflikt z portem listenera domyślnego, port poza zakresem, adres spoza maszyny, IMAP jeszcze nie.
                    var conflict = await admin.PostAsJsonAsync("api/admin/listeners", new { name = "Clash", protocol = "SMTP", bindAddress = "127.0.0.1", port = context.SmtpPortNumber });
                    conflict.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    (await Json(conflict)).GetProperty("errors").GetProperty("port")[0].GetString().Should().Contain("Default SMTP");
                    var invalid = await admin.PostAsJsonAsync("api/admin/listeners", new { name = "Bad", protocol = "FTP", bindAddress = "203.0.113.9", port = 70000 });
                    invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    var errors = (await Json(invalid)).GetProperty("errors");
                    errors.TryGetProperty("port", out _).Should().BeTrue();
                    errors.TryGetProperty("bindAddress", out _).Should().BeTrue();
                    errors.TryGetProperty("protocol", out _).Should().BeTrue();

                    // Port zajęty przez inny proces: 409, nic nie zapisane.
                    var occupied = new TcpListener(IPAddress.Loopback, 0);
                    occupied.Start();
                    int busyPort = ((IPEndPoint)occupied.LocalEndpoint).Port;
                    try
                    {
                        var busy = await admin.PostAsJsonAsync("api/admin/listeners", new { name = "Busy", protocol = "SMTP", bindAddress = "127.0.0.1", port = busyPort });
                        busy.StatusCode.Should().Be(HttpStatusCode.Conflict);
                        (await Json(busy)).GetProperty("code").GetString().Should().Be("StartFailed");
                        JsonDocument.Parse(await admin.GetStringAsync("api/admin/listeners")).RootElement.GetArrayLength().Should().Be(3);

                        // Drugi port SMTP (StartTLS jak domyślny).
                        int partnerPort = FreePort();
                        var created = await admin.PostAsJsonAsync("api/admin/listeners",
                            new { name = "Partner", protocol = "smtp", bindAddress = "127.0.0.1", port = partnerPort, tlsMode = "StartTls" });
                        created.StatusCode.Should().Be(HttpStatusCode.Created);
                        var partner = await Json(created);
                        partner.GetProperty("status").GetString().Should().Be("Running");
                        Guid partnerId = partner.GetProperty("id").GetGuid();

                        Send(context.SmtpPortNumber, "via-default");
                        Send(partnerPort, "via-partner");
                        for (int i = 0; i < 50 && (await Subjects(admin)).Length < 2; i++) await Task.Delay(200);
                        (await Subjects(admin)).Should().Equal("via-default", "via-partner");

                        // Użytkownik z regułą SMTP_LISTENER widzi tylko pocztę z drugiego listenera i nie ma API listenerów.
                        var user = await admin.PostAsJsonAsync("api/admin/users", new { userName = "partner", role = "User", password = Temp, confirmPassword = Temp });
                        user.StatusCode.Should().Be(HttpStatusCode.Created);
                        Guid userId = (await Json(user)).GetProperty("id").GetGuid();
                        (await admin.PutAsJsonAsync($"api/admin/users/{userId}/access-rules",
                            new { rules = new[] { new { type = "SMTP_LISTENER", value = $"127.0.0.1:{partnerPort}" } } })).StatusCode.Should().Be(HttpStatusCode.OK);

                        var cookies = new CookieContainer();
                        var partnerUser = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false }) { BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, "") };
                        await E2EAuthHelper.LoginAsync(partnerUser, cookies, context.BaseUrl, "partner", Temp);
                        (await partnerUser.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                            .StatusCode.Should().Be(HttpStatusCode.OK);
                        await E2EAuthHelper.LoginAsync(partnerUser, cookies, context.BaseUrl, "partner", Own);
                        (await Subjects(partnerUser)).Should().Equal("via-partner");
                        (await partnerUser.GetAsync("api/admin/listeners")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await partnerUser.PostAsJsonAsync("api/admin/listeners", new { name = "Mine", protocol = "SMTP", bindAddress = "127.0.0.1", port = FreePort() }))
                            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

                        // Zmiana na zajęty port: 409 z rollbackiem, stary port nadal przyjmuje pocztę.
                        var toBusy = await admin.PutAsJsonAsync($"api/admin/listeners/{partnerId}",
                            new { name = "Partner", protocol = "SMTP", bindAddress = "127.0.0.1", port = busyPort, tlsMode = "StartTls", expectedVersion = 1 });
                        toBusy.StatusCode.Should().Be(HttpStatusCode.Conflict);
                        var toBusyJson = await Json(toBusy);
                        toBusyJson.GetProperty("rolledBack").GetBoolean().Should().BeTrue();
                        toBusyJson.GetProperty("listener").GetProperty("port").GetInt32().Should().Be(partnerPort);
                        Send(partnerPort, "via-partner-after-rollback");

                        // Zmiana na wolny port: nasłuch przeniesiony, wersja rośnie, stara wersja = 409.
                        int movedPort = FreePort();
                        var moved = await admin.PutAsJsonAsync($"api/admin/listeners/{partnerId}",
                            new { name = "Partner", protocol = "SMTP", bindAddress = "127.0.0.1", port = movedPort, tlsMode = "StartTls", expectedVersion = 1 });
                        moved.StatusCode.Should().Be(HttpStatusCode.OK);
                        (await Json(moved)).GetProperty("version").GetInt32().Should().Be(2);
                        Accepts(movedPort).Should().BeTrue();
                        Accepts(partnerPort).Should().BeFalse();
                        Send(movedPort, "via-moved");
                        (await admin.PutAsJsonAsync($"api/admin/listeners/{partnerId}",
                            new { name = "Partner", protocol = "SMTP", bindAddress = "127.0.0.1", port = movedPort, expectedVersion = 1 }))
                            .StatusCode.Should().Be(HttpStatusCode.Conflict);

                        // Usunięcie zamyka port; domyślny działa dalej.
                        (await admin.DeleteAsync($"api/admin/listeners/{partnerId}?expectedVersion=2")).StatusCode.Should().Be(HttpStatusCode.NoContent);
                        Accepts(movedPort).Should().BeFalse();
                        Send(context.SmtpPortNumber, "via-default-2");
                        for (int i = 0; i < 50 && (await Subjects(admin)).Length < 5; i++) await Task.Delay(200);
                        (await Subjects(admin)).Should().Equal("via-default", "via-default-2", "via-moved", "via-partner", "via-partner-after-rollback");
                    }
                    finally
                    {
                        occupied.Stop();
                    }
                }).GetAwaiter().GetResult();
            });
        }

        [Fact]
        public void AdministratorAddsImapAndPop3Listeners_ClientsReadMailOnExtraPorts()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    Send(context.SmtpPortNumber, "for-extra-ports");
                    for (int i = 0; i < 50 && (await Subjects(admin)).Length < 1; i++) await Task.Delay(200);

                    int imapPort = FreePort();
                    var imap = await admin.PostAsJsonAsync("api/admin/listeners",
                        new { name = "IMAP STARTTLS", protocol = "IMAP", bindAddress = "127.0.0.1", port = imapPort, tlsMode = "StartTls" });
                    imap.StatusCode.Should().Be(HttpStatusCode.Created);
                    int pop3Port = FreePort();
                    var pop3 = await admin.PostAsJsonAsync("api/admin/listeners",
                        new { name = "POP3 TLS", protocol = "POP3", bindAddress = "127.0.0.1", port = pop3Port, tlsMode = "ImplicitTls" });
                    pop3.StatusCode.Should().Be(HttpStatusCode.Created);

                    using (var client = CreateImapClientWithLogging())
                    {
                        client.ServerCertificateValidationCallback = (s, c, h, e) => true;
                        client.CheckCertificateRevocation = false;
                        client.Connect("127.0.0.1", imapPort, SecureSocketOptions.StartTls);
                        client.IsSecure.Should().BeTrue();
                        AuthenticateImapAsAdmin(client, context);
                        client.Inbox.Open(MailKit.FolderAccess.ReadOnly);
                        client.Inbox.Count.Should().Be(1);
                        client.Disconnect(true);
                    }

                    using (var client = CreatePop3ClientWithLogging())
                    {
                        client.ServerCertificateValidationCallback = (s, c, h, e) => true;
                        client.CheckCertificateRevocation = false;
                        client.Connect("127.0.0.1", pop3Port, SecureSocketOptions.SslOnConnect);
                        AuthenticatePop3AsAdmin(client, context);
                        client.GetMessage(0).Subject.Should().Be("for-extra-ports");
                        client.Disconnect(true);
                    }

                    // Port IMAP listenera domyślnego jest zajęty przez proces: walidacja odrzuca dodatkowy POP3 na tym porcie.
                    var clash = await admin.PostAsJsonAsync("api/admin/listeners",
                        new { name = "Clash", protocol = "POP3", bindAddress = "127.0.0.1", port = context.ImapPortNumber });
                    clash.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    (await Json(clash)).GetProperty("errors").GetProperty("port")[0].GetString().Should().Contain("Default IMAP");

                    var states = JsonDocument.Parse(await admin.GetStringAsync("api/admin/listeners")).RootElement.EnumerateArray()
                        .ToDictionary(l => l.GetProperty("name").GetString(), l => l.GetProperty("status").GetString());
                    states["IMAP STARTTLS"].Should().Be("Running");
                    states["POP3 TLS"].Should().Be("Running");
                    states["Default IMAP"].Should().Be("Running");
                    states["Default POP3"].Should().Be("Running");
                }).GetAwaiter().GetResult();
            });
        }
    }
}
