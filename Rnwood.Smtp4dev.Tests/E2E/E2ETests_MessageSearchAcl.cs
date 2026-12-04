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
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Xunit;
using Xunit.Abstractions;

namespace Rnwood.Smtp4dev.Tests.E2E
{
    /// <summary>
    /// Etap 7 (ADR-024) na prawdziwym procesie: wyszukiwanie strukturalne i liczniki dla dwóch użytkowników
    /// z różnymi regułami (reguły zapisane w bazie procesu). Kryterium pasujące do cudzej wiadomości daje
    /// <c>rowCount = 0</c>, liczniki obejmują tylko zakres, a błędne parametry dają 400 bez danych.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_MessageSearchAcl : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_MessageSearchAcl(ITestOutputHelper output) : base(output)
        {
        }

        private static async Task<HttpClient> Login(Uri baseUrl, string user, string password)
        {
            var cookies = new CookieContainer();
            var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
            {
                BaseAddress = E2EAuthHelper.Combine(baseUrl, ""),
            };
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, user, password);
            return client;
        }

        private static async Task<HttpClient> CreateAndLogin(HttpClient admin, Uri baseUrl, string dbPath, string name, string recipient)
        {
            var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = name, role = "User", password = Temp, confirmPassword = Temp });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
            Guid id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

            var options = new DbContextOptionsBuilder<Smtp4devDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            using (var db = new Smtp4devDbContext(options))
            {
                var group = new AccessRuleGroup { UserId = id, Operator = AccessRuleGroupOperator.Or };
                group.Rules.Add(new AccessRule { Type = AccessRuleType.RECIPIENT_EMAIL, Value = recipient });
                db.AccessRuleGroups.Add(group);
                db.SaveChanges();
            }

            var first = await Login(baseUrl, name, Temp);
            (await first.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return await Login(baseUrl, name, Own);
        }

        private void Send(E2ETestContext context, string to, string cc, string subject, string messageId)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse(to));
            message.Cc.Add(MailboxAddress.Parse(cc));
            message.Subject = subject;
            message.MessageId = messageId;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            // Koperta: odbiorcą jest tylko adres To (Cc jest wyłącznie nagłówkiem).
            smtp.Send(message, MailboxAddress.Parse("sender@sender.example"), new[] { MailboxAddress.Parse(to) });
            smtp.Disconnect(true);
        }

        private static async Task<(int RowCount, string[] Subjects)> Search(HttpClient client, string query)
        {
            var response = await client.GetAsync("api/messages?pageSize=50&" + query);
            response.StatusCode.Should().Be(HttpStatusCode.OK, query);
            var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            return (json.GetProperty("rowCount").GetInt32(),
                json.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s).ToArray());
        }

        private static async Task<JsonElement> Counts(HttpClient client) =>
            JsonDocument.Parse(await client.GetStringAsync("api/messages/counts")).RootElement;

        [Fact]
        public void StructuredSearchAndCounts_AreLimitedToEachUsersScope()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    context.DbPath.Should().NotBeNull("test zakłada reguły bezpośrednio w pliku bazy procesu");
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    var alice = await CreateAndLogin(admin, context.BaseUrl, context.DbPath, "alice", "alice@example.com");
                    var bob = await CreateAndLogin(admin, context.BaseUrl, context.DbPath, "bob", "bob@example.com");

                    Send(context, "alice@example.com", "carol@cc.example", "for-alice", "alice-1@e2e.example");
                    Send(context, "bob@example.com", "dave@cc.example", "for-bob", "bob-1@e2e.example");
                    for (int i = 0; i < 50 && (await Search(admin, "")).RowCount < 2; i++) await Task.Delay(200);
                    (await Search(admin, "")).Subjects.Should().Equal("for-alice", "for-bob");

                    // Każde kryterium pasujące do wiadomości boba daje alice pusty wynik i rowCount 0.
                    string[] bobOnly =
                    {
                        "subject=for-bob", "messageId=%3Cbob-1%40e2e.example%3E", "cc=dave", "rcptTo=bob%40",
                        "to=bob%40example.com", "searchTerms=for-bob",
                    };
                    foreach (string query in bobOnly)
                    {
                        var forAlice = await Search(alice, query);
                        forAlice.RowCount.Should().Be(0, query);
                        forAlice.Subjects.Should().BeEmpty(query);
                        (await Search(bob, query)).Subjects.Should().Equal(new[] { "for-bob" }, query);
                    }

                    // Kryteria pasujące do obu wiadomości: każdy widzi tylko swoją.
                    string[] both =
                    {
                        "mailFrom=sender%40sender.example", "from=sender", $"listener={context.SmtpPortNumber}",
                        "hasAttachments=false", "receivedFrom=2000-01-01T00:00:00Z", "cc=cc.example",
                    };
                    foreach (string query in both)
                    {
                        (await Search(alice, query)).Subjects.Should().Equal(new[] { "for-alice" }, query);
                        (await Search(bob, query)).Subjects.Should().Equal(new[] { "for-bob" }, query);
                        (await Search(admin, query)).RowCount.Should().Be(2, query);
                    }

                    // Stronicowanie: jedna strona po jednej wiadomości, rowCount tylko w zakresie.
                    var paged = JsonDocument.Parse(await alice.GetStringAsync("api/messages?pageSize=1&page=1&sortColumn=subject")).RootElement;
                    paged.GetProperty("rowCount").GetInt32().Should().Be(1);
                    paged.GetProperty("pageCount").GetInt32().Should().Be(1);

                    // Liczniki tylko w zakresie.
                    foreach (var client in new[] { alice, bob })
                    {
                        var counts = await Counts(client);
                        counts.GetArrayLength().Should().Be(1);
                        counts[0].GetProperty("name").GetString().Should().Be("Default");
                        counts[0].GetProperty("total").GetInt32().Should().Be(1);
                        counts[0].GetProperty("unread").GetInt32().Should().Be(1);
                    }

                    (await Counts(admin))[0].GetProperty("total").GetInt32().Should().Be(2);

                    // Błędne parametry: 400 z nazwą pola, bez danych wiadomości.
                    foreach (var (query, field) in new[] { ("sourceIp=not-an-ip", "sourceIp"), ("listener=abc", "listener"), ("sortColumn=BodyText", "sortColumn"), ("page=0", "page") })
                    {
                        var response = await alice.GetAsync("api/messages?" + query);
                        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, query);
                        string body = await response.Content.ReadAsStringAsync();
                        JsonDocument.Parse(body).RootElement.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(body);
                        body.Should().NotContain("for-bob").And.NotContain("for-alice");
                    }

                    // Anonimowo: 401, także liczniki.
                    using var anonymous = new HttpClient { BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, "") };
                    (await anonymous.GetAsync("api/messages/counts")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                }).GetAwaiter().GetResult();
            });
        }
    }
}
