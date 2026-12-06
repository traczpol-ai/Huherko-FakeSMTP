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
                await page.Locator("#relay-rule-0-value-0").FillAsync("not a domain!");
                await Assertions.Expect(page.Locator("#relay-rules-dirty")).ToBeVisibleAsync();
                await page.Locator("#relay-rules-save").ClickAsync();

                // Błąd walidacji przy polu, nic nie zapisane.
                await Assertions.Expect(page.Locator("#relay-rule-0 .relay-error")).ToContainTextAsync("domen");
                var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(baseUrl);
                var stored = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                Assert.Equal(0, stored.GetProperty("rules").GetArrayLength());

                await page.Locator("#relay-rule-0-value-0").FillAsync("Customer.TEST");
                await page.Locator("#relay-rules-save").ClickAsync();
                await Assertions.Expect(page.Locator("#relay-rules-dirty")).ToHaveCountAsync(0);
                await Assertions.Expect(page.Locator("#relay-rule-0-value-0")).ToHaveValueAsync("customer.test");

                stored = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                var rule = stored.GetProperty("rules").EnumerateArray().Single();
                Assert.Equal("Klient testowy", rule.GetProperty("name").GetString());
                Assert.Equal("FORWARD", rule.GetProperty("action").GetString());
                Assert.Equal("AUTOMATIC", rule.GetProperty("scope").GetString());
                Assert.Equal("RECIPIENT_DOMAIN", rule.GetProperty("conditions")[0].GetProperty("type").GetString());

                // Test bez wysyłki: jeden adres pasuje, drugi zostaje (blokada domyślna).
                await page.Locator(".relay-test .el-collapse-item__header").ClickAsync();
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
