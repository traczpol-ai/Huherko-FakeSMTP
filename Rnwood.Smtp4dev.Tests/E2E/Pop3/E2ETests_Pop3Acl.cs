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
using MailKit.Net.Pop3;
using MailKit.Security;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Rnwood.Smtp4dev.Tests.E2E.Pop3
{
    /// <summary>
    /// Etap 9 (ADR-026) na prawdziwym procesie i prawdziwym kliencie POP3 (MailKit): konta z bazy, dwóch użytkowników
    /// z różnymi regułami (zapisane w bazie procesu, API reguł to etap 10) i różnymi uprawnieniami, anonimowy POP3 i hasło
    /// tymczasowe odrzucone, DELE włączone konfiguracją, usunięcie przy QUIT z powiadomieniem SignalR dla drugiego użytkownika.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_Pop3Acl : E2ETests
    {
        private const string Temp = "Tymczasowe-Haslo-Zielone-2026";
        private const string Own = "Wlasne-Haslo-Niebieskie-Nowe7";

        public E2ETests_Pop3Acl(ITestOutputHelper output) : base(output)
        {
        }

        private static async Task<Guid> CreateUser(HttpClient admin, string name, bool canDelete)
        {
            var created = await admin.PostAsJsonAsync("api/admin/users", new { userName = name, role = "User", password = Temp, confirmPassword = Temp });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
            Guid id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
            (await admin.PutAsJsonAsync($"api/admin/users/{id}", new { canDeleteMessages = canDelete, canMarkMessagesRead = true }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            return id;
        }

        private static async Task<CookieContainer> ChangePasswordInWeb(Uri baseUrl, string name)
        {
            var cookies = new CookieContainer();
            using var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
            {
                BaseAddress = E2EAuthHelper.Combine(baseUrl, ""),
            };
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, name, Temp);
            (await client.PostAsJsonAsync("api/account/change-password", new { currentPassword = Temp, newPassword = Own, confirmPassword = Own }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            await E2EAuthHelper.LoginAsync(client, cookies, baseUrl, name, Own);
            return cookies;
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

        private Pop3Client Pop3Connect(E2ETestContext context)
        {
            var client = CreatePop3ClientWithLogging();
            client.Connect(context.Pop3Host == "localhost" ? "127.0.0.1" : context.Pop3Host, context.Pop3PortNumber, SecureSocketOptions.None);
            return client;
        }

        private static string[] Subjects(Pop3Client client) =>
            Enumerable.Range(0, client.Count).Select(i => client.GetMessage(i).Subject).OrderBy(s => s).ToArray();

        [Fact]
        public void TwoUsersWithDifferentRulesAndPermissions_OverRealPop3Client()
        {
            var options = new E2ETestOptions();
            options.EnvironmentVariables["ServerOptions__Pop3DeleteEnabled"] = "true";

            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    context.DbPath.Should().NotBeNull("test zakłada reguły bezpośrednio w pliku bazy procesu");
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    Guid aliceId = await CreateUser(admin, "alice", canDelete: true);
                    Guid bobId = await CreateUser(admin, "bob", canDelete: false);
                    AddRecipientRule(context.DbPath, aliceId, "alice@example.com");
                    AddRecipientRule(context.DbPath, bobId, "bob@example.com");

                    Send(context, "for-alice", "alice@example.com");
                    Send(context, "for-bob", "bob@example.com");
                    Send(context, "for-both", "alice@example.com", "bob@example.com");
                    for (int i = 0; i < 50; i++)
                    {
                        var count = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("rowCount").GetInt32();
                        if (count >= 3) break;
                        await Task.Delay(200);
                    }

                    // Anonimowy POP3 domyślnie wyłączony (dawniej dowolne hasło), hasło tymczasowe trzeba najpierw zmienić w Web.
                    using (var anonymous = Pop3Connect(context))
                    {
                        Action anon = () => anonymous.Authenticate("user", "password");
                        anon.Should().Throw<AuthenticationException>();
                    }

                    using (var temp = Pop3Connect(context))
                    {
                        Action login = () => temp.Authenticate("alice", Temp);
                        login.Should().Throw<AuthenticationException>();
                    }

                    await ChangePasswordInWeb(context.BaseUrl, "alice");
                    var bobCookies = await ChangePasswordInWeb(context.BaseUrl, "bob");

                    using (var bob = Pop3Connect(context))
                    {
                        bob.Authenticate("bob", Own);
                        Subjects(bob).Should().Equal("for-bob", "for-both");

                        // Bob bez uprawnienia usuwania: DELE odrzucone przez serwer.
                        Action delete = () => bob.DeleteMessage(0);
                        delete.Should().Throw<Pop3CommandException>();
                        bob.Disconnect(true);
                    }

                    var bobEvents = new ConcurrentQueue<string>();
                    await using var bobHub = new HubConnectionBuilder()
                        .WithUrl(E2EAuthHelper.Combine(context.BaseUrl, "hubs/notifications"), o => o.Cookies = bobCookies)
                        .Build();
                    bobHub.On<string>("messageschanged", mailbox => bobEvents.Enqueue("messageschanged:" + mailbox));
                    await bobHub.StartAsync();

                    using (var alice = Pop3Connect(context))
                    {
                        alice.Authenticate("alice", Own);
                        Subjects(alice).Should().Equal("for-alice", "for-both");
                        int both = Enumerable.Range(0, alice.Count).Single(i => alice.GetMessage(i).Subject == "for-both");
                        alice.DeleteMessage(both);
                        alice.Disconnect(true);
                    }

                    for (int i = 0; i < 50 && bobEvents.IsEmpty; i++) await Task.Delay(200);
                    bobEvents.Should().Contain("messageschanged:Default");

                    using (var bob = Pop3Connect(context))
                    {
                        bob.Authenticate("bob", Own);
                        Subjects(bob).Should().Equal("for-bob");
                        bob.Disconnect(true);
                    }

                    var adminList = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement
                        .GetProperty("results").EnumerateArray().Select(r => r.GetProperty("subject").GetString()).OrderBy(s => s);
                    adminList.Should().Equal("for-alice", "for-bob");
                }).GetAwaiter().GetResult();
            }, options);
        }
    }
}
