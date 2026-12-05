using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Playwright;
using MimeKit;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 10a (ADR-027): administrator ustawia regułę w panelu Users (podgląd przed zapisem), a zalogowany
    /// użytkownik od razu, bez przeładowania strony, widzi tylko swoje wiadomości.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_AccessRules : E2ETestsWebUIBase
    {
        private const string TempPassword = "Tymczasowe-Haslo-Zolte-26";
        private const string OwnPassword = "Wlasne-Haslo-Fioletowe-Nowe9";

        public E2ETests_WebUI_AccessRules(ITestOutputHelper output) : base(output)
        {
        }

        private static void Send(int smtpPort, string to, string subject)
        {
            using var smtp = new SmtpClient();
            smtp.ServerCertificateValidationCallback = GetCertvalidationCallbackHandler();
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            smtp.Connect("localhost", smtpPort, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(message);
            smtp.Disconnect(true);
        }

        [Fact]
        public void Administrator_SetsRuleInUi_UserImmediatelySeesOnlyOwnMessages()
        {
            RunUITestAsync(nameof(Administrator_SetsRuleInUi_UserImmediatelySeesOnlyOwnMessages), async (page, baseUrl, smtpPortNumber) =>
            {
                var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(baseUrl);
                var created = await admin.PostAsJsonAsync("api/admin/users",
                    new { userName = "erin", role = "User", password = TempPassword, confirmPassword = TempPassword });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);

                Send(smtpPortNumber, "erin@example.com", "for-erin");
                Send(smtpPortNumber, "other@example.com", "for-other");
                for (int i = 0; i < 50; i++)
                {
                    var count = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement.GetProperty("rowCount").GetInt32();
                    if (count >= 2) break;
                    await Task.Delay(200);
                }

                // Użytkownik loguje się, zanim ma reguły: nie widzi niczego.
                await using var userContext = await page.Context.Browser!.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true });
                var userPage = await userContext.NewPageAsync();
                await userPage.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                await userPage.Locator("#login-username").FillAsync("erin");
                await userPage.Locator("#login-password").FillAsync(TempPassword);
                await userPage.Locator("#login-submit").ClickAsync();
                await userPage.WaitForURLAsync(new Regex("#/change-password"));
                await userPage.Locator("#cp-current").FillAsync(TempPassword);
                await userPage.Locator("#cp-new").FillAsync(OwnPassword);
                await userPage.Locator("#cp-confirm").FillAsync(OwnPassword);
                await userPage.Locator("#cp-submit").ClickAsync();
                await Assertions.Expect(userPage.Locator("#maintabs")).ToBeVisibleAsync();
                var userList = userPage.Locator(".messagelist").First;
                await Assertions.Expect(userList).ToBeVisibleAsync();
                await Assertions.Expect(userList).Not.ToContainTextAsync("for-erin");

                // Administrator: panel reguł, błędna wartość, podgląd, zapis.
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/users").ToString());
                var row = page.Locator("#useradmin-table tr", new PageLocatorOptions { HasTextString = "erin" });
                await Assertions.Expect(row).ToContainTextAsync("No rules");
                await row.Locator(".useradmin-rules").ClickAsync();
                var dialog = page.Locator(".acl-dialog");
                await Assertions.Expect(dialog).ToBeVisibleAsync();

                await dialog.Locator("#acl-add").ClickAsync();
                await dialog.Locator(".acl-rule-value input").FillAsync("not-an-address");
                await dialog.Locator("#acl-preview").ClickAsync();
                await Assertions.Expect(dialog.Locator(".acl-rule-error")).ToBeVisibleAsync();

                await dialog.Locator(".acl-rule-value input").FillAsync("Erin@Example.com");
                await dialog.Locator("#acl-preview").ClickAsync();
                await Assertions.Expect(dialog.Locator("#acl-preview-total")).ToHaveTextAsync("1");
                await Assertions.Expect(dialog.Locator("#acl-preview-result")).ToContainTextAsync("for-erin");
                await Assertions.Expect(dialog.Locator("#acl-preview-result")).Not.ToContainTextAsync("for-other");

                await dialog.Locator("#acl-save").ClickAsync();
                await Assertions.Expect(dialog.Locator(".acl-rule-value input")).ToHaveValueAsync("erin@example.com");
                await Assertions.Expect(dialog.Locator("#acl-preview-result")).ToContainTextAsync("Użytkownik widzi");
                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "access-rules-dialog.png") });
                }

                await dialog.Locator("button", new LocatorLocatorOptions { HasTextString = "Close" }).ClickAsync();
                await Assertions.Expect(row).ToContainTextAsync("1 rule");

                // Użytkownik: bez przeładowania strony lista pokazuje tylko jego wiadomość.
                await Assertions.Expect(userList).ToContainTextAsync("for-erin", new LocatorAssertionsToContainTextOptions { Timeout = 15000 });
                await Assertions.Expect(userList).Not.ToContainTextAsync("for-other");
                await userPage.ReloadAsync();
                await Assertions.Expect(userPage.Locator(".messagelist").First).ToContainTextAsync("for-erin");
                await Assertions.Expect(userPage.Locator(".messagelist").First).Not.ToContainTextAsync("for-other");
            });
        }
    }
}
