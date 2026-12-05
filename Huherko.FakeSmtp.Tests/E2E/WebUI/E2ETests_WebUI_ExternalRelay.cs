using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 10b (ADR-028): administrator widzi czytelny stan zewnętrznego relay (znacznik w pasku i alert w Settings >
    /// Message Relay), Compose jest wyłączony z wyjaśnieniem; zwykły User nie widzi ani stanu relay, ani ustawień, ani Compose.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_ExternalRelay : E2ETestsWebUIBase
    {
        private const string TempPassword = "Tymczasowe-Haslo-Brazowe-26";
        private const string OwnPassword = "Wlasne-Haslo-Granatowe-Nowe5";

        public E2ETests_WebUI_ExternalRelay(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void AdministratorSeesRelayOff_UserSeesNoRelayOrSettings()
        {
            // Edytowalne ustawienia (inaczej --nousersettings blokuje cały formularz).
            string settingsDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fakesmtp-e2e-ui-relay-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(settingsDir);
            try
            {
            RunUITestAsync(nameof(AdministratorSeesRelayOff_UserSeesNoRelayOrSettings), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(baseUrl.ToString());
                await Assertions.Expect(page.Locator("#maintabs")).ToBeVisibleAsync();

                var relayState = page.Locator("#relay-state");
                await Assertions.Expect(relayState).ToHaveTextAsync("External relay: OFF");
                var compose = page.Locator("button", new PageLocatorOptions { HasTextString = "Compose" });
                await Assertions.Expect(compose).ToBeDisabledAsync();
                await Assertions.Expect(compose).ToHaveAttributeAsync("title", new Regex("External relay and delivery are disabled"));

                // Znacznik otwiera ustawienia; zakładka Message Relay pokazuje stan i przełącznik zgody.
                await relayState.ClickAsync();
                await page.Locator(".el-tabs__item", new PageLocatorOptions { HasTextString = "Message Relay" }).ClickAsync();
                var alert = page.Locator("#relay-state-alert");
                await Assertions.Expect(alert).ToContainTextAsync("External relay and delivery: OFF");
                await Assertions.Expect(alert).ToContainTextAsync("No message leaves Huherko FakeSMTP");

                // Włączenie zgody bez serwera SMTP: formularz od razu mówi, że nic nie zostanie wysłane (bez zapisu).
                await page.Locator(".el-form-item", new PageLocatorOptions { Has = page.Locator("#relay-enabled-switch") })
                    .Locator(".el-switch").ClickAsync();
                await Assertions.Expect(alert).ToContainTextAsync("ON, but no SMTP server configured");
                await Assertions.Expect(relayState).ToHaveTextAsync("External relay: OFF", new LocatorAssertionsToHaveTextOptions { Timeout = 2000 });

                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "relay-settings.png") });
                }

                // Zwykły User: bez znacznika relay, bez ustawień, bez Compose.
                var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(baseUrl);
                var created = await admin.PostAsJsonAsync("api/admin/users",
                    new { userName = "dave", role = "User", password = TempPassword, confirmPassword = TempPassword });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);

                await using var userContext = await page.Context.Browser!.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true });
                var userPage = await userContext.NewPageAsync();
                await userPage.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                await userPage.Locator("#login-username").FillAsync("dave");
                await userPage.Locator("#login-password").FillAsync(TempPassword);
                await userPage.Locator("#login-submit").ClickAsync();
                await userPage.WaitForURLAsync(new Regex("#/change-password"));
                await userPage.Locator("#cp-current").FillAsync(TempPassword);
                await userPage.Locator("#cp-new").FillAsync(OwnPassword);
                await userPage.Locator("#cp-confirm").FillAsync(OwnPassword);
                await userPage.Locator("#cp-submit").ClickAsync();
                await Assertions.Expect(userPage.Locator("#maintabs")).ToBeVisibleAsync();
                await Assertions.Expect(userPage.Locator(".messagelist").First).ToBeVisibleAsync();

                await Assertions.Expect(userPage.Locator("#relay-state")).ToHaveCountAsync(0);
                await Assertions.Expect(userPage.Locator("button[title='Settings']")).ToHaveCountAsync(0);
                await Assertions.Expect(userPage.Locator("button", new PageLocatorOptions { HasTextString = "Compose" })).ToHaveCountAsync(0);
            }, new UITestOptions { UserSettingsDir = settingsDir });
            }
            finally
            {
                try { System.IO.Directory.Delete(settingsDir, true); } catch { }
            }
        }
    }
}
