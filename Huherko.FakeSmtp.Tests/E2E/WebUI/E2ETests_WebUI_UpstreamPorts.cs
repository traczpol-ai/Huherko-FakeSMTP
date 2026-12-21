using System;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Playwright;
using MimeKit;
using Huherko.FakeSmtp.Tests.E2E.WebUI.PageModel;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// ADR-049 w przeglądarce: pole Do przy odpowiedzi bierze Reply-To (błąd z upstream issue #2158),
    /// zaznaczanie wielu wiadomości z hurtowym usuwaniem oraz wyłączanie odwracania kolorów podglądu w trybie ciemnym.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_UpstreamPorts : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_UpstreamPorts(ITestOutputHelper output) : base(output)
        {
        }

        private static async Task SendAsync(int smtpPort, string subject, Action<MimeMessage> customize = null, MimeEntity body = null)
        {
            using var smtp = new SmtpClient();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("author@lab.test"));
            message.To.Add(MailboxAddress.Parse("inbox@lab.test"));
            message.Subject = subject;
            message.Body = body ?? new TextPart("plain") { Text = "Body " + subject };
            customize?.Invoke(message);
            await smtp.ConnectAsync("localhost", smtpPort, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            await smtp.SendAsync(new MailKit.SendRequest(message));
            await smtp.DisconnectAsync(true);
        }

        private static ILocator Row(IPage page, string subject) =>
            page.Locator(".messagelist table.el-table__body tr", new PageLocatorOptions { HasTextString = subject });

        private static ILocator DialogInput(IPage page, string label) =>
            page.Locator(".el-dialog .el-form-item")
                .Filter(new LocatorFilterOptions { Has = page.Locator("label", new PageLocatorOptions { HasTextRegex = new Regex("^" + label + "$") }) })
                .Locator("input").First;

        [Fact]
        public void Reply_UsesReplyToHeader_NotReceivedHeader()
        {
            using var fakeRelay = new FakeSmtpRelayServer();
            var options = new UITestOptions();
            options.EnvironmentVariables["RelayOptions__Enabled"] = "true";
            options.EnvironmentVariables["RelayOptions__SmtpServer"] = "127.0.0.1";
            options.EnvironmentVariables["RelayOptions__SmtpPort"] = fakeRelay.Port.ToString();
            options.EnvironmentVariables["RelayOptions__TlsMode"] = "None";

            RunUITestAsync(nameof(Reply_UsesReplyToHeader_NotReceivedHeader), async (page, baseUrl, smtpPort) =>
            {
                await SendAsync(smtpPort, "reply-to-test", m =>
                {
                    m.Headers.Add("Received", "from mx.partner.test by relay.partner.test; Sat, 6 Dec 2026 10:00:00 +0000");
                    m.ReplyTo.Add(MailboxAddress.Parse("replies@lab.test"));
                    m.To.Add(MailboxAddress.Parse("colleague@lab.test"));
                });

                await page.GotoAsync(baseUrl.ToString());
                await Row(page, "reply-to-test").ClickAsync();

                var reply = page.Locator(".messageview .el-dropdown .el-button", new PageLocatorOptions { HasTextString = "Reply" }).First;
                await Assertions.Expect(reply).ToBeEnabledAsync();
                await reply.ClickAsync();
                await Assertions.Expect(DialogInput(page, "To")).ToHaveValueAsync("replies@lab.test");
                await page.Locator(".el-dialog button", new PageLocatorOptions { HasTextString = "Cancel" }).ClickAsync();

                // Odpowiedz wszystkim: Reply-To i adresaci To.
                await page.Locator(".messageview .el-dropdown .el-dropdown__caret-button").ClickAsync();
                await page.Locator(".el-dropdown-menu__item", new PageLocatorOptions { HasTextString = "Reply All" }).ClickAsync();
                await Assertions.Expect(DialogInput(page, "To")).ToHaveValueAsync("replies@lab.test, inbox@lab.test, colleague@lab.test");
            }, options);
        }

        [Fact]
        public void MultiSelect_DeletesCheckedMessagesOnly()
        {
            RunUITestAsync(nameof(MultiSelect_DeletesCheckedMessagesOnly), async (page, baseUrl, smtpPort) =>
            {
                foreach (string subject in new[] { "bulk-keep", "bulk-del-1", "bulk-del-2" })
                {
                    await SendAsync(smtpPort, subject);
                }

                await page.GotoAsync(baseUrl.ToString());
                foreach (string subject in new[] { "bulk-keep", "bulk-del-1", "bulk-del-2" })
                {
                    await Assertions.Expect(Row(page, subject)).ToBeVisibleAsync();
                }

                await Row(page, "bulk-del-1").Locator(".selectcolumn .el-checkbox").ClickAsync();
                await Row(page, "bulk-del-2").Locator(".selectcolumn .el-checkbox").ClickAsync();

                var delete = page.Locator(".messagelist .deletebutton");
                await Assertions.Expect(delete).ToHaveTextAsync(new Regex("Delete from server \\(2\\)"));
                await delete.ClickAsync();
                await page.Locator(".el-message-box__btns button", new PageLocatorOptions { HasTextString = "Delete" }).ClickAsync();

                await Assertions.Expect(Row(page, "bulk-del-1")).ToHaveCountAsync(0);
                await Assertions.Expect(Row(page, "bulk-del-2")).ToHaveCountAsync(0);
                await Assertions.Expect(Row(page, "bulk-keep")).ToBeVisibleAsync();
                await Assertions.Expect(delete).ToHaveTextAsync(new Regex("^\\s*Delete from server\\s*$"));

                // Zaznaczenie przetrwa odświeżenie listy po nadejściu nowej wiadomości.
                await SendAsync(smtpPort, "bulk-sel-1");
                await SendAsync(smtpPort, "bulk-sel-2");
                await Assertions.Expect(Row(page, "bulk-sel-2")).ToBeVisibleAsync();
                await Row(page, "bulk-sel-1").Locator(".selectcolumn .el-checkbox").ClickAsync();
                await Row(page, "bulk-sel-2").Locator(".selectcolumn .el-checkbox").ClickAsync();
                await SendAsync(smtpPort, "bulk-sel-3");
                await Assertions.Expect(Row(page, "bulk-sel-3")).ToBeVisibleAsync();
                await page.WaitForTimeoutAsync(1000);
                var checkedRows = page.Locator(".messagelist table.el-table__body tr").Filter(new LocatorFilterOptions { Has = page.Locator(".el-checkbox.is-checked") });
                await Assertions.Expect(checkedRows).ToHaveCountAsync(2);
                await Assertions.Expect(delete).ToHaveTextAsync(new Regex("Delete from server \\(2\\)"));

                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "multi-select.png") });
                }
            });
        }

        [Fact]
        public void DarkMode_PreviewInversion_CanBeTurnedOff_AndIsRemembered()
        {
            RunUITestAsync(nameof(DarkMode_PreviewInversion_CanBeTurnedOff_AndIsRemembered), async (page, baseUrl, smtpPort) =>
            {
                await SendAsync(smtpPort, "dark-invert-test", body: new TextPart("html")
                {
                    Text = "<html><body style=\"background:#ffffff\"><div style=\"background:#ff0000;color:#fff\">brand red</div></body></html>",
                });

                await page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Dark });
                await page.GotoAsync(baseUrl.ToString());
                await page.EvaluateAsync("() => localStorage.setItem('fakesmtp-client-settings', JSON.stringify({ pageSize: 25, autoViewNewMessages: false, darkMode: 'dark' }))");
                await page.ReloadAsync();
                await Assertions.Expect(page.Locator("html")).ToHaveClassAsync(new Regex("\\bdark\\b"));

                await Row(page, "dark-invert-test").ClickAsync();
                var frame = page.Locator("iframe.htmlview");
                await Assertions.Expect(frame).ToBeVisibleAsync();
                await Assertions.Expect(frame).ToHaveCSSAsync("filter", new Regex("invert"));

                var toggle = page.Locator(".messageview .previewinverttoggle");
                await Assertions.Expect(toggle).ToBeVisibleAsync();
                await toggle.ClickAsync();
                await Assertions.Expect(frame).ToHaveCSSAsync("filter", "none");
                await Assertions.Expect(page.Locator("html")).ToHaveClassAsync(new Regex("no-preview-invert"));

                // Ustawienie zapamiętane w przeglądarce.
                await page.ReloadAsync();
                await Row(page, "dark-invert-test").ClickAsync();
                await Assertions.Expect(page.Locator("iframe.htmlview")).ToHaveCSSAsync("filter", "none");
                string stored = await page.EvaluateAsync<string>("() => localStorage.getItem('fakesmtp-client-settings')");
                Assert.Contains("\"invertPreviewInDarkMode\":false", stored);

                // Ponowne włączenie przywraca odwracanie.
                await page.Locator(".messageview .previewinverttoggle").ClickAsync();
                await Assertions.Expect(page.Locator("iframe.htmlview")).ToHaveCSSAsync("filter", new Regex("invert"));
            });
        }
    }
}
