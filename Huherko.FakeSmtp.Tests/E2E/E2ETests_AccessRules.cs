using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using MailKit.Search;
using MailKit.Security;
using Microsoft.AspNetCore.SignalR.Client;
using MimeKit;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 10a (ADR-027) na prawdziwym procesie: API reguł tylko dla administratora, walidacja z nazwą pola,
    /// podgląd „co widzi użytkownik” oraz zmiana reguł działająca od następnego żądania Web, polecenia IMAP w otwartej
    /// sesji i sesji POP3, bez restartu; otwarte SPA użytkownika dostaje sygnał odświeżenia.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_AccessRules : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_AccessRules(ITestOutputHelper output) : base(output)
        {
        }

        private void Send(E2ETestContext context, string subject, string to)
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
            smtp.Send(message);
            smtp.Disconnect(true);
        }

        private static async Task<string[]> WebSubjects(HttpClient client)
        {
            var json = JsonDocument.Parse(await client.GetStringAsync("api/messages?pageSize=50")).RootElement;
            return json.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s).ToArray();
        }

        private static string[] ImapSubjects(IMailFolder folder)
        {
            var uids = folder.Search(SearchQuery.All);
            return uids.Count == 0
                ? Array.Empty<string>()
                : folder.Fetch(uids, MessageSummaryItems.Envelope).Select(m => m.Envelope.Subject).OrderBy(s => s).ToArray();
        }

        private string[] Pop3Subjects(E2ETestContext context)
        {
            using var pop3 = CreatePop3ClientWithLogging();
            pop3.Connect(context.Pop3Host == "localhost" ? "127.0.0.1" : context.Pop3Host, context.Pop3PortNumber, SecureSocketOptions.None);
            pop3.Authenticate("alice", Own);
            string[] subjects = Enumerable.Range(0, pop3.Count).Select(i => pop3.GetMessage(i).Subject).OrderBy(s => s).ToArray();
            pop3.Disconnect(true);
            return subjects;
        }

        private static Task<HttpResponseMessage> PutRules(HttpClient client, Guid userId, object body) =>
            client.PutAsJsonAsync($"api/admin/users/{userId}/access-rules", body);

        [Fact]
        public void AdministratorChangesRules_UserScopeChangesImmediately_InWebImapAndPop3()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = "alice", role = "User", password = Temp, confirmPassword = Temp });
                    created.StatusCode.Should().Be(HttpStatusCode.Created);
                    Guid aliceId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

                    // Walidacja: 400 z nazwą pola, nic nie zapisane.
                    var invalid = await PutRules(admin, aliceId, new { rules = new[] { new { type = "SOURCE_IP_SUBNET", value = "192.168.1.77/24" } } });
                    invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");
                    problem.GetProperty("rules[0].value")[0].GetString().Should().Contain("192.168.1.0/24");
                    (await PutRules(admin, aliceId, new { rules = new[] { new { type = "NOPE", value = "x" } } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

                    var saved = await PutRules(admin, aliceId, new { rules = new[] { new { type = "recipient_email", value = "<Alice@Example.COM>" } } });
                    saved.StatusCode.Should().Be(HttpStatusCode.OK);
                    saved.Headers.CacheControl?.NoStore.Should().BeTrue();
                    var savedJson = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement;
                    var savedRule = savedJson.GetProperty("groups")[0].GetProperty("rules")[0];
                    savedRule.GetProperty("type").GetString().Should().Be("RECIPIENT_EMAIL");
                    savedRule.GetProperty("value").GetString().Should().Be("alice@example.com");
                    string version = savedJson.GetProperty("version").GetString();

                    Send(context, "for-alice", "alice@example.com");
                    Send(context, "for-bob", "bob@example.com");
                    for (int i = 0; i < 50 && (await WebSubjects(admin)).Length < 2; i++) await Task.Delay(200);

                    // Podgląd zapisanych i proponowanych reguł.
                    var preview = JsonDocument.Parse(await admin.GetStringAsync($"api/admin/users/{aliceId}/access-rules/preview")).RootElement;
                    preview.GetProperty("total").GetInt32().Should().Be(1);
                    preview.GetProperty("recent")[0].GetProperty("subject").GetString().Should().Be("for-alice");
                    var proposed = await admin.PostAsJsonAsync($"api/admin/users/{aliceId}/access-rules/preview",
                        new { rules = new[] { new { type = "SENDER_DOMAIN", value = "sender.example" } } });
                    JsonDocument.Parse(await proposed.Content.ReadAsStringAsync()).RootElement.GetProperty("total").GetInt32().Should().Be(2);

                    // Użytkownik: Web (cookie), SignalR, otwarta sesja IMAP.
                    var cookies = new CookieContainer();
                    var alice = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false }) { BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, "") };
                    await E2EAuthHelper.LoginAsync(alice, cookies, context.BaseUrl, "alice", Temp);
                    (await alice.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                        .StatusCode.Should().Be(HttpStatusCode.OK);
                    await E2EAuthHelper.LoginAsync(alice, cookies, context.BaseUrl, "alice", Own);

                    // Zwykły użytkownik nie ma dostępu do API reguł (także do własnych).
                    (await alice.GetAsync($"api/admin/users/{aliceId}/access-rules")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await alice.GetAsync($"api/admin/users/{aliceId}/access-rules/preview")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await PutRules(alice, aliceId, new { rules = new[] { new { type = "SENDER_DOMAIN", value = "sender.example" } } }))
                        .StatusCode.Should().Be(HttpStatusCode.Forbidden);
                    (await alice.GetAsync("api/admin/access-rule-types")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                    (await WebSubjects(alice)).Should().Equal("for-alice");

                    var events = new ConcurrentQueue<string>();
                    await using var hub = new HubConnectionBuilder()
                        .WithUrl(E2EAuthHelper.Combine(context.BaseUrl, "hubs/notifications"), o => o.Cookies = cookies)
                        .Build();
                    hub.On("mailboxeschanged", () => events.Enqueue("mailboxeschanged"));
                    await hub.StartAsync();

                    using var imap = CreateImapClientWithLogging();
                    imap.Connect("localhost", context.ImapPortNumber, SecureSocketOptions.None);
                    imap.Authenticate("alice", Own);
                    imap.Inbox.Open(FolderAccess.ReadOnly);
                    ImapSubjects(imap.Inbox).Should().Equal("for-alice");
                    Pop3Subjects(context).Should().Equal("for-alice");

                    // Zmiana reguł (z kontrolą wersji): od następnego żądania i polecenia, bez restartu i bez ponownego logowania.
                    var stale = await PutRules(admin, aliceId, new { expectedVersion = "0000000000000000", rules = new[] { new { type = "SENDER_DOMAIN", value = "x.example" } } });
                    stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await PutRules(admin, aliceId, new { expectedVersion = version, rules = new[] { new { type = "RECIPIENT_EMAIL", value = "bob@example.com" } } }))
                        .StatusCode.Should().Be(HttpStatusCode.OK);

                    (await WebSubjects(alice)).Should().Equal("for-bob");
                    ImapSubjects(imap.Inbox).Should().Equal("for-bob");
                    Pop3Subjects(context).Should().Equal("for-bob");
                    for (int i = 0; i < 50 && events.IsEmpty; i++) await Task.Delay(100);
                    events.Should().Contain("mailboxeschanged");

                    // Usunięcie reguł = brak dostępu.
                    (await PutRules(admin, aliceId, new { rules = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await WebSubjects(alice)).Should().BeEmpty();
                    ImapSubjects(imap.Inbox).Should().BeEmpty();
                    Pop3Subjects(context).Should().BeEmpty();
                    JsonDocument.Parse(await admin.GetStringAsync("api/admin/users")).RootElement.EnumerateArray()
                        .Single(u => u.GetProperty("userName").GetString() == "alice").GetProperty("accessRuleCount").GetInt32().Should().Be(0);

                    imap.Disconnect(true);
                }).GetAwaiter().GetResult();
            });
        }
    }
}
