using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// ADR-048: administrator definiuje reguły relay w zakładce „Relay rules”: na starcie brak reguł, błąd walidacji
    /// przy polu, zapis, test reguł bez wysyłki (dopasowanie i blokada domyślna).
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_RelayRules : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_RelayRules(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void AdministratorDefinesAndTestsRelayRules()
        {
            RunUITestAsync(nameof(AdministratorDefinesAndTestsRelayRules), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/relay-rules").ToString());
                await Assertions.Expect(page.Locator("#relay-rules-empty")).ToBeVisibleAsync();
                await Assertions.Expect(page.Locator("#relay-rules-state")).ToContainTextAsync("External relay: OFF");

                await page.Locator("#relay-rules-add").ClickAsync();
                await page.Locator("#relay-rule-name-0").FillAsync("Klient testowy");
                await page.Locator("#relay-rule-expression-0").FillAsync("NOT_A_FIELD = customer.test");
                await page.Locator("#relay-rule-host-0").FillAsync("127.0.0.1");
                await page.Locator("#relay-rule-port-0").FillAsync("2525");
                await Assertions.Expect(page.Locator("#relay-rules-dirty")).ToBeVisibleAsync();
                await page.Locator("#relay-rules-save").ClickAsync();

                // The server rejects the unknown field; the error is shown next to the expression and nothing is stored.
                await Assertions.Expect(page.Locator("#relay-rule-0 .relay-error").First).ToBeVisibleAsync();
                var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(baseUrl);
                var stored = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                Assert.Equal(0, stored.GetProperty("rules").GetArrayLength());

                await page.Locator("#relay-rule-expression-0").FillAsync("RECIPIENT_DOMAIN = customer.test");
                await page.Locator("#relay-rules-save").ClickAsync();
                // Saving a rule while the external relay is off may ask for a confirmation; accept it when it appears.
                var confirm = page.Locator(".el-message-box__btns .el-button--primary");
                try { await confirm.ClickAsync(new LocatorClickOptions { Timeout = 3000 }); } catch (TimeoutException) { }
                await Assertions.Expect(page.Locator("#relay-rules-dirty")).ToHaveCountAsync(0);

                stored = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                var rule = stored.GetProperty("rules").EnumerateArray().Single();
                Assert.Equal("Klient testowy", rule.GetProperty("name").GetString());
                Assert.Equal("FORWARD", rule.GetProperty("action").GetString());
                Assert.Equal("AUTOMATIC", rule.GetProperty("scope").GetString());
                Assert.Contains("RECIPIENT_DOMAIN", rule.GetProperty("expression").GetString());

                // Test bez wysyłki: jeden adres pasuje, drugi zostaje (blokada domyślna).
                await page.Locator(".relay-test .el-collapse-item__header").ClickAsync();
                // The section opens with an animation. A click while the button still moves can press in one place and release in another,
                // and then the browser sends no click to the button.
                await Assertions.Expect(page.Locator(".relay-test [class*='el-collapse-transition']")).ToHaveCountAsync(0);
                await page.Locator("#relay-test-sender").FillAsync("app@sender.test");
                await page.Locator("#relay-test-recipients").FillAsync("a@customer.test, b@other.test");
                await page.Locator("#relay-test-run").ClickAsync();
                var result = page.Locator("#relay-test-result");
                await Assertions.Expect(result).ToContainTextAsync("Sent to a@customer.test");
                await Assertions.Expect(result).ToContainTextAsync("Not sent (no rule matches)");
                await Assertions.Expect(result).ToContainTextAsync("#1 Klient testowy");

                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "relay-rules.png"), FullPage = true });
                }
            });
        }
    }
}
