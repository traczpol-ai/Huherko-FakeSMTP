using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Xunit;
using Xunit.Abstractions;

namespace Rnwood.Smtp4dev.Tests.E2E
{
    /// <summary>
    /// Etap 6 (ADR-023) na prawdziwym procesie: dwóch użytkowników z różnymi regułami RECIPIENT_EMAIL (reguły zapisane
    /// w bazie procesu, bo API reguł to etap 10). Lista, dostęp po ID, RAW/EML, załącznik, oznaczanie, usuwanie
    /// i powiadomienia SignalR działają tylko w zakresie; cudza wiadomość = 404 jak nieistniejąca.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_MessageAcl : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_MessageAcl(ITestOutputHelper output) : base(output)
        {
        }

        private sealed record Session(HttpClient Client, System.Net.CookieContainer Cookies);

        private static async Task<Session> Login(Uri baseUrl, string user, string password)
        {
            var cookies = new System.Net.CookieContainer();
            var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
            {
                BaseAddress = E2EAuthHelper.Combine(baseUrl, ""),
            };
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, user, password);
            return new Session(client, cookies);
        }

        private static async Task<Guid> CreateUser(HttpClient admin, string name)
        {
            var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = name, role = "User", password = Temp, confirmPassword = Temp });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
            Guid id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
            (await admin.PutAsJsonAsync($"api/admin/users/{id}", new { canDeleteMessages = true, canMarkMessagesRead = true }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return id;
        }

        private static async Task<Session> FirstLogin(Uri baseUrl, string name)
        {
            var first = await Login(baseUrl, name, Temp);
            (await first.Client.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return await Login(baseUrl, name, Own);
        }

        private static void AddRecipientRule(string dbPath, Guid userId, string address)
        {
            var options = new DbContextOptionsBuilder<Smtp4devDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            using var db = new Smtp4devDbContext(options);
            var group = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.Or };
            group.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = address });
            db.AccessRuleGroups.Add(group);
            db.SaveChanges();
        }

        private void Send(E2ETestContext context, string to, string subject)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            var body = new BodyBuilder { TextBody = "Body " + subject, HtmlBody = $"<p>{subject}</p>" };
            body.Attachments.Add("secret.txt", System.Text.Encoding.UTF8.GetBytes("SECRET-" + subject), new ContentType("text", "plain"));
            message.Body = body.ToMessageBody();
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(message);
            smtp.Disconnect(true);
        }

        private static async Task<Dictionary<string, Guid>> ListSubjects(HttpClient client)
        {
            var json = JsonDocument.Parse(await client.GetStringAsync("api/messages?pageSize=50")).RootElement;
            return json.GetProperty("results").EnumerateArray()
                .ToDictionary(r => r.GetProperty("subject").GetString(), r => r.GetProperty("id").GetGuid());
        }

        private static async Task<Dictionary<string, Guid>> WaitForSubjects(HttpClient client, int count)
        {
            for (int i = 0; i < 50; i++)
            {
                var subjects = await ListSubjects(client);
                if (subjects.Count >= count) return subjects;
                await Task.Delay(200);
            }

            return await ListSubjects(client);
        }

        private static string FindPartId(JsonElement element, string namePrefix)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                    && name.GetString().StartsWith(namePrefix) && element.TryGetProperty("id", out var id))
                {
                    return id.GetString();
                }

                foreach (var p in element.EnumerateObject())
                {
                    string found = FindPartId(p.Value, namePrefix);
                    if (found != null) return found;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in element.EnumerateArray())
                {
                    string found = FindPartId(e, namePrefix);
                    if (found != null) return found;
                }
            }

            return null;
        }

        private static async Task<HubConnection> Connect(Uri baseUrl, Session session, ConcurrentQueue<string> events)
        {
            var hub = new HubConnectionBuilder()
                .WithUrl(E2EAuthHelper.Combine(baseUrl, "hubs/notifications"), o => o.Cookies = session.Cookies)
                .Build();
            hub.On<string>("messageschanged", mailbox => events.Enqueue("messageschanged:" + mailbox));
            hub.On<string>("folderschanged", mailbox => events.Enqueue("folderschanged:" + mailbox));
            await hub.StartAsync();
            return hub;
        }

        [Fact]
        public void TwoUsersWithDifferentRules_SeeOnlyOwnMessages_AcrossApiAndSignalR()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    context.DbPath.Should().NotBeNull("test zakłada reguły bezpośrednio w pliku bazy procesu");
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    Guid aliceId = await CreateUser(admin, "alice");
                    Guid bobId = await CreateUser(admin, "bob");
                    AddRecipientRule(context.DbPath, aliceId, "alice@example.com");
                    AddRecipientRule(context.DbPath, bobId, "bob@example.com");

                    Send(context, "alice@example.com", "for-alice");
                    Send(context, "bob@example.com", "for-bob");
                    var all = await WaitForSubjects(admin, 2);
                    all.Keys.Should().BeEquivalentTo("for-alice", "for-bob");
                    Guid bobsMessage = all["for-bob"];
                    string bobsPart = FindPartId(JsonDocument.Parse(await admin.GetStringAsync($"api/messages/{bobsMessage}")).RootElement, "secret.txt");
                    bobsPart.Should().NotBeNull();

                    var alice = await FirstLogin(context.BaseUrl, "alice");
                    var bob = await FirstLogin(context.BaseUrl, "bob");

                    // Lista i liczniki po zakresie.
                    (await ListSubjects(alice.Client)).Keys.Should().Equal("for-alice");
                    (await ListSubjects(bob.Client)).Keys.Should().Equal("for-bob");
                    var search = JsonDocument.Parse(await alice.Client.GetStringAsync("api/messages?searchTerms=for-bob")).RootElement;
                    search.GetProperty("rowCount").GetInt32().Should().Be(0);
                    (await alice.Client.GetStringAsync("api/mailboxes")).Should().Contain("\"Default\"");

                    // Dostęp po ID / zmiana URL: cudza wiadomość daje tę samą odpowiedź co nieistniejąca.
                    Guid missing = Guid.NewGuid();
                    string[] paths =
                    {
                        "", "/raw", "/source", "/download", "/plaintext", "/html",
                        $"/part/{bobsPart}/content", $"/part/{bobsPart}/source", $"/part/{bobsPart}/raw",
                    };
                    foreach (string path in paths)
                    {
                        var foreign = await alice.Client.GetAsync($"api/messages/{bobsMessage}{path}");
                        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound, path);
                        string foreignBody = await foreign.Content.ReadAsStringAsync();
                        foreignBody.Should().NotContain("SECRET").And.NotContain("for-bob");

                        var none = await alice.Client.GetAsync($"api/messages/{missing}{path}");
                        none.StatusCode.Should().Be(HttpStatusCode.NotFound, path);
                        foreignBody.Replace(bobsMessage.ToString(), "ID").Should().Be(
                            (await none.Content.ReadAsStringAsync()).Replace(missing.ToString(), "ID"), path);

                        (await bob.Client.GetAsync($"api/messages/{bobsMessage}{path}")).StatusCode.Should().Be(HttpStatusCode.OK, path);
                    }

                    (await bob.Client.GetStringAsync($"api/messages/{bobsMessage}/part/{bobsPart}/source")).Should().Contain("SECRET-for-bob");
                    (await alice.Client.PostAsync($"api/messages/{bobsMessage}/markRead", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
                    (await alice.Client.DeleteAsync($"api/messages/{bobsMessage}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
                    (await alice.Client.DeleteAsync("api/messages/*")).StatusCode.Should().Be(HttpStatusCode.OK);
                    (await admin.GetAsync($"api/messages/{bobsMessage}")).StatusCode.Should().Be(HttpStatusCode.OK, "wiadomość boba przetrwała działania alice");
                    (await ListSubjects(admin)).Keys.Should().Equal("for-bob");

                    // SignalR: zdarzenie o nowej wiadomości dla alice trafia tylko do alice (i administratora).
                    var aliceEvents = new ConcurrentQueue<string>();
                    var bobEvents = new ConcurrentQueue<string>();
                    await using var aliceHub = await Connect(context.BaseUrl, alice, aliceEvents);
                    await using var bobHub = await Connect(context.BaseUrl, bob, bobEvents);

                    Send(context, "alice@example.com", "for-alice-2");
                    for (int i = 0; i < 50 && aliceEvents.IsEmpty; i++) await Task.Delay(200);
                    aliceEvents.Should().Contain("messageschanged:Default");
                    await Task.Delay(1500);
                    bobEvents.Should().BeEmpty();

                    // Klient nie może wywołać metod wysyłających (dawne publiczne metody huba).
                    int aliceCount = aliceEvents.Count;
                    Func<Task> invoke = () => bobHub.InvokeAsync("OnMessagesChanged", "Default");
                    await invoke.Should().ThrowAsync<HubException>();
                    await Task.Delay(500);
                    aliceEvents.Count.Should().Be(aliceCount);
                }).GetAwaiter().GetResult();
            });
        }
    }
}
