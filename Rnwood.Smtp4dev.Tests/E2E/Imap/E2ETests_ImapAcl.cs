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
using MailKit.Search;
using MailKit.Security;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Rnwood.Smtp4dev.Tests.E2E.Imap
{
    /// <summary>
    /// Etap 8 (ADR-025) na prawdziwym procesie i prawdziwym kliencie IMAP (MailKit): konta z bazy, dwóch użytkowników
    /// z różnymi regułami (reguły zapisane w bazie procesu, API reguł to etap 10) i różnymi uprawnieniami, anonimowy
    /// IMAP wyłączony, powiadomienie SignalR po usunięciu przez IMAP.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_ImapAcl : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_ImapAcl(ITestOutputHelper output) : base(output)
        {
        }

        private static async Task<Guid> CreateUser(HttpClient admin, string name, bool canMarkRead, bool canDelete)
        {
            var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = name, role = "User", password = Temp, confirmPassword = Temp });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
            Guid id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
            (await admin.PutAsJsonAsync($"api/admin/users/{id}", new { canDeleteMessages = canDelete, canMarkMessagesRead = canMarkRead }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return id;
        }

        private static async Task<(HttpClient Client, CookieContainer Cookies)> ChangePasswordInWeb(Uri baseUrl, string name)
        {
            var cookies = new CookieContainer();
            var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
            {
                BaseAddress = E2EAuthHelper.Combine(baseUrl, ""),
            };
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, name, Temp);
            (await client.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, name, Own);
            return (client, cookies);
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

        private void Send(E2ETestContext context, string subject, params string[] to)
        {
            using var smtp = CreateSmtpClientWithLogging();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            foreach (string address in to) message.To.Add(MailboxAddress.Parse(address));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(message);
            smtp.Disconnect(true);
        }

        private ImapClient ImapLogin(E2ETestContext context, string user, string password)
        {
            var client = CreateImapClientWithLogging();
            client.Connect("localhost", context.ImapPortNumber, SecureSocketOptions.None);
            client.Authenticate(user, password);
            return client;
        }

        private static string[] Subjects(IMailFolder folder)
        {
            var uids = folder.Search(SearchQuery.All);
            return uids.Count == 0
                ? Array.Empty<string>()
                : folder.Fetch(uids, MessageSummaryItems.Envelope).Select(m => m.Envelope.Subject).OrderBy(s => s).ToArray();
        }

        [Fact]
        public void TwoUsersWithDifferentRulesAndPermissions_OverRealImapClient()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    context.DbPath.Should().NotBeNull("test zakłada reguły bezpośrednio w pliku bazy procesu");
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    Guid aliceId = await CreateUser(admin, "alice", canMarkRead: true, canDelete: true);
                    Guid bobId = await CreateUser(admin, "bob", canMarkRead: false, canDelete: false);
                    AddRecipientRule(context.DbPath, aliceId, "alice@example.com");
                    AddRecipientRule(context.DbPath, bobId, "bob@example.com");

                    Send(context, "for-alice", "alice@example.com");
                    Send(context, "for-bob", "bob@example.com");
                    Send(context, "for-both", "alice@example.com", "bob@example.com");

                    // Anonimowy IMAP domyślnie wyłączony; konto z tymczasowym hasłem musi najpierw zmienić je w Web.
                    using (var anonymous = CreateImapClientWithLogging())
                    {
                        anonymous.Connect("localhost", context.ImapPortNumber, SecureSocketOptions.None);
                        Action anon = () => anonymous.Authenticate("user", "password");
                        anon.Should().Throw<AuthenticationException>();
                        Action temp = () => anonymous.Authenticate("alice", Temp);
                        temp.Should().Throw<AuthenticationException>();
                    }

                    await ChangePasswordInWeb(context.BaseUrl, "alice");
                    var bobWeb = await ChangePasswordInWeb(context.BaseUrl, "bob");

                    using var alice = ImapLogin(context, "alice", Own);
                    using var bob = ImapLogin(context, "bob", Own);

                    // Poczekaj, aż wszystkie trzy wiadomości zostaną zapisane (zapis jest asynchroniczny).
                    for (int i = 0; i < 50; i++)
                    {
                        var count = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("rowCount").GetInt32();
                        if (count >= 3) break;
                        await Task.Delay(200);
                    }

                    alice.GetFolders(alice.PersonalNamespaces[0]).Select(f => f.FullName).Should().Equal("INBOX");
                    alice.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite);
                    Subjects(alice.Inbox).Should().Equal("for-alice", "for-both");
                    alice.Inbox.Search(SearchQuery.SubjectContains("for-bob")).Should().BeEmpty();

                    bob.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadOnly, "bob nie ma uprawnień oznaczania ani usuwania");
                    Subjects(bob.Inbox).Should().Equal("for-bob", "for-both");

                    // FETCH po UID cudzej wiadomości nic nie zwraca.
                    var bobUids = bob.Inbox.Search(SearchQuery.SubjectContains("for-bob"));
                    alice.Inbox.Fetch(bobUids, MessageSummaryItems.Envelope).Should().BeEmpty();

                    // Bob bez uprawnień: serwer odmawia STORE (sprawdzone surową sesją, MailKit sam nie wysyła STORE do READ-ONLY).
                    var bothUid = alice.Inbox.Search(SearchQuery.SubjectContains("for-both")).Single();
                    using (var raw = new RawImapSession(context.ImapPortNumber))
                    {
                        raw.Command($"a1 LOGIN bob {Own}").Should().StartWith("a1 OK");
                        raw.Command("a2 SELECT INBOX").Should().StartWith("a2 OK [READ-ONLY]");
                        raw.Command($"a3 UID STORE {bothUid.Id} +FLAGS (\\Deleted)").Should().StartWith("a3 NO [NOPERM]");
                        raw.Command($"a4 UID STORE {bothUid.Id} +FLAGS (\\Seen)").Should().StartWith("a4 NO [NOPERM]");
                        raw.Command("a5 APPEND INBOX {5}").Should().StartWith("a5 NO [NOPERM]");
                        raw.Command("a6 NOOP").Should().StartWith("a6 OK");
                    }

                    // Alice z uprawnieniami usuwa wspólną wiadomość; bob (podłączony do SignalR) dostaje zdarzenie.
                    var bobEvents = new ConcurrentQueue<string>();
                    await using var bobHub = new HubConnectionBuilder()
                        .WithUrl(E2EAuthHelper.Combine(context.BaseUrl, "hubs/notifications"), o => o.Cookies = bobWeb.Cookies)
                        .Build();
                    bobHub.On<string>("messageschanged", mailbox => bobEvents.Enqueue("messageschanged:" + mailbox));
                    await bobHub.StartAsync();

                    alice.Inbox.AddFlags(bothUid, MessageFlags.Deleted, true);
                    alice.Inbox.Expunge();

                    for (int i = 0; i < 50 && bobEvents.IsEmpty; i++) await Task.Delay(200);
                    bobEvents.Should().Contain("messageschanged:Default");

                    bob.Inbox.Close();
                    bob.Inbox.Open(FolderAccess.ReadOnly);
                    Subjects(bob.Inbox).Should().Equal("for-bob");
                    var adminList = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement
                        .GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s);
                    adminList.Should().Equal("for-alice", "for-bob");
                }).GetAwaiter().GetResult();
            });
        }
    }
}
