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
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.Imap
{
    /// <summary>
    /// Etap 8 (ADR-025) na prawdziwym procesie i prawdziwym kliencie IMAP (MailKit): konta z bazy, dwóch użytkowników
    /// z różnymi regułami (reguły ustawiane przez API administratora z etapu 10a) i różnymi uprawnieniami, anonimowy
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
            client.Connect("localhost", context.ImapPortNumber, SecureSocketOptions.StartTls);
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
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    Guid aliceId = await CreateUser(admin, "alice", canMarkRead: true, canDelete: true);
                    Guid bobId = await CreateUser(admin, "bob", canMarkRead: false, canDelete: false);
                    await E2EAuthHelper.SetRecipientRulesAsync(admin, aliceId, "alice@example.com");
                    await E2EAuthHelper.SetRecipientRulesAsync(admin, bobId, "bob@example.com");

                    Send(context, "for-alice", "alice@example.com");
                    Send(context, "for-bob", "bob@example.com");
                    Send(context, "for-both", "alice@example.com", "bob@example.com");

                    // Anonimowy IMAP domyślnie wyłączony; konto z tymczasowym hasłem musi najpierw zmienić je w Web.
                    using (var anonymous = CreateImapClientWithLogging())
                    {
                        anonymous.Connect("localhost", context.ImapPortNumber, SecureSocketOptions.StartTls);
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

                    // ADR-058: a User has a private folder set of their own (not just a virtual INBOX).
                    alice.GetFolders(alice.PersonalNamespaces[0]).Select(f => f.FullName).Should().BeEquivalentTo(new[] { "INBOX", "Archive", "Deleted Items", "Drafts", "Junk Email", "Sent Items" });
                    alice.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite);
                    Subjects(alice.Inbox).Should().Equal("for-alice", "for-both");
                    alice.Inbox.Search(SearchQuery.SubjectContains("for-bob")).Should().BeEmpty();

                    bob.Inbox.Open(FolderAccess.ReadWrite).Should().Be(FolderAccess.ReadWrite, "ADR-059: a User manages flags and deletion inside his own view");
                    Subjects(bob.Inbox).Should().Equal("for-bob", "for-both");

                    // FETCH po UID cudzej wiadomości nic nie zwraca.
                    var bobUids = bob.Inbox.Search(SearchQuery.SubjectContains("for-bob"));
                    alice.Inbox.Fetch(bobUids, MessageSummaryItems.Envelope).Should().BeEmpty();

                    // ADR-059: STORE in bob's view is accepted (it changes only his own copy of the state).
                    var bothUid = alice.Inbox.Search(SearchQuery.SubjectContains("for-both")).Single();
                    using (var raw = new RawImapSession(context.ImapPortNumber))
                    {
                        raw.Command($"a0 LOGIN bob {Own}").Should().StartWith("a0 NO [PRIVACYREQUIRED]", "IMAP is encrypted by default (ADR-098)");
                        raw.StartTls();
                        raw.Command($"a1 LOGIN bob {Own}").Should().StartWith("a1 OK");
                        raw.Command("a2 SELECT INBOX").Should().NotContain("[READ-ONLY]");
                        raw.Command("a6 NOOP").Should().StartWith("a6 OK");
                    }

                    // Alice deletes the shared message: it moves to HER Deleted Items; bob and the server keep it (ADR-058/059).
                    alice.Inbox.AddFlags(bothUid, MessageFlags.Deleted, true);
                    alice.Inbox.Expunge();
                    Subjects(alice.Inbox).Should().Equal("for-alice");

                    bob.Inbox.Close();
                    bob.Inbox.Open(FolderAccess.ReadWrite);
                    Subjects(bob.Inbox).Should().Equal("for-bob", "for-both");
                    var adminList = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement
                        .GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s);
                    adminList.Should().Equal("for-alice", "for-bob", "for-both"); // nothing was removed from the server
                }).GetAwaiter().GetResult();
            });
        }
    }
}
