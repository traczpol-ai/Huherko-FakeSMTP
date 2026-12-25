using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 11b (ADR-031): administrator widzi listenery domyślne (tylko do odczytu), dodaje listener w zakładce
    /// Listeners, widzi błąd pola przy niepoprawnym porcie i komunikat o rollbacku przy zajętym porcie, usuwa listener.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_Listeners : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_Listeners(ITestOutputHelper output) : base(output)
        {
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        [Fact]
        public void Administrator_ManagesListenersInUi()
        {
            RunUITestAsync(nameof(Administrator_ManagesListenersInUi), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/listeners").ToString());
                var table = page.Locator("#listeners-table");
                await Assertions.Expect(table).ToContainTextAsync("Default SMTP");
                await Assertions.Expect(table).ToContainTextAsync("Default IMAP");
                await Assertions.Expect(table).ToContainTextAsync("Default POP3");
                var defaultRow = page.Locator("#listeners-table tr", new PageLocatorOptions { HasTextString = "Default SMTP" });
                await Assertions.Expect(defaultRow).ToContainTextAsync("Running");
                await Assertions.Expect(defaultRow).ToContainTextAsync("Change in Settings");

                // Nowy listener: najpierw konflikt z portem SMTP domyślnego (błąd pola), potem poprawny port.
                await page.Locator("#listeners-new").ClickAsync();
                var dialog = page.Locator("#listener-dialog");
                await Assertions.Expect(dialog).ToBeVisibleAsync();
                await dialog.Locator("#listener-name").FillAsync("Partner SMTP");
                await dialog.Locator("#listener-port").FillAsync(smtpPortNumber.ToString());
                await dialog.Locator("#listener-submit").ClickAsync();
                await Assertions.Expect(dialog.Locator(".el-form-item__error")).ToContainTextAsync("Default SMTP");

                int port = FreePort();
                await dialog.Locator("#listener-port").FillAsync(port.ToString());
                await dialog.Locator("#listener-validate").ClickAsync();
                await Assertions.Expect(dialog.Locator(".listener-validate-ok")).ToBeVisibleAsync();
                await dialog.Locator("#listener-submit").ClickAsync();
                await Assertions.Expect(dialog).ToBeHiddenAsync();
                var row = page.Locator("#listeners-table tr", new PageLocatorOptions { HasTextString = "Partner SMTP" });
                await Assertions.Expect(row).ToContainTextAsync("Running");
                await Assertions.Expect(row).ToContainTextAsync($"127.0.0.1:{port}");

                // Zmiana na port zajęty przez inny proces: komunikat, listener dalej działa na starym porcie.
                var occupied = new TcpListener(IPAddress.Loopback, 0);
                occupied.Start();
                try
                {
                    int busy = ((IPEndPoint)occupied.LocalEndpoint).Port;
                    await row.Locator(".listener-edit").ClickAsync();
                    await Assertions.Expect(dialog).ToBeVisibleAsync();
                    await dialog.Locator("#listener-port").FillAsync(busy.ToString());
                    await dialog.Locator("#listener-submit").ClickAsync();
                    await Assertions.Expect(dialog.Locator(".listener-dialog-error")).ToContainTextAsync("could not start");
                    await Assertions.Expect(dialog.Locator(".listener-rolledback")).ToBeVisibleAsync();

                    string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                    if (!string.IsNullOrEmpty(screenshotDir))
                    {
                        await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "listeners-rollback.png") });
                    }

                    await dialog.Locator("button", new LocatorLocatorOptions { HasTextString = "Cancel" }).ClickAsync();
                    await Assertions.Expect(row).ToContainTextAsync($"127.0.0.1:{port}");
                }
                finally
                {
                    occupied.Stop();
                }

                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR")))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR"), "listeners-list.png") });
                }

                // Usunięcie z potwierdzeniem.
                await row.Locator(".listener-delete").ClickAsync();
                await page.Locator(".el-message-box button", new PageLocatorOptions { HasTextString = "Delete" }).ClickAsync();
                await Assertions.Expect(table).Not.ToContainTextAsync("Partner SMTP");

                // ADR-099: a new IMAP listener is encrypted; without TLS it is saved only when the administrator accepts the risk.
                await page.Locator("#listeners-new").ClickAsync();
                await dialog.Locator("#listener-protocol .el-radio", new LocatorLocatorOptions { HasTextString = "IMAP" }).ClickAsync();
                await Assertions.Expect(dialog.Locator(".el-form-item", new LocatorLocatorOptions { Has = page.Locator("#listener-tls") })).ToContainTextAsync("STARTTLS");
                await dialog.Locator("#listener-name").FillAsync("Open IMAP");
                await dialog.Locator("#listener-port").FillAsync(FreePort().ToString());
                await dialog.Locator(".el-form-item .el-select").ClickAsync();
                await page.Locator(".el-select-dropdown__item:visible", new PageLocatorOptions { HasTextString = "None" }).ClickAsync();
                var risk = page.Locator(".el-message-box", new PageLocatorOptions { HasTextString = "without encryption" });
                await dialog.Locator("#listener-submit").ClickAsync();
                await risk.Locator("button", new LocatorLocatorOptions { HasTextString = "Cancel" }).ClickAsync();
                await Assertions.Expect(risk).ToBeHiddenAsync();
                await Assertions.Expect(dialog).ToBeVisibleAsync();
                await Assertions.Expect(table).Not.ToContainTextAsync("Open IMAP");
                await dialog.Locator("#listener-submit").ClickAsync();
                await risk.Locator("button", new LocatorLocatorOptions { HasTextString = "Accept the risk" }).ClickAsync();
                await Assertions.Expect(dialog).ToBeHiddenAsync();
                await Assertions.Expect(table).ToContainTextAsync("Open IMAP");
            });
        }
    }
}
