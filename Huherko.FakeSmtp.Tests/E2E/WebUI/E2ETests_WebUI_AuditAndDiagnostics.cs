using System;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 14 (ADR-033, ADR-034): administrator przegląda audit log (wpis logowania, filtr wyniku, szczegóły),
    /// otwiera diagnostykę i uruchamia retencję ręcznie; zakładka Retention w ustawieniach.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_AuditAndDiagnostics : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_AuditAndDiagnostics(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void Administrator_BrowsesAuditLog_AndRunsRetentionFromDiagnostics()
        {
            RunUITestAsync(nameof(Administrator_BrowsesAuditLog_AndRunsRetentionFromDiagnostics), async (page, baseUrl, smtpPortNumber) =>
            {
                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");

                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/audit").ToString());
                var table = page.Locator("#audit-table");
                await Assertions.Expect(table).ToContainTextAsync("auth.login.succeeded");
                await Assertions.Expect(table).ToContainTextAsync("auth.bootstrap.admin_created");
                await Assertions.Expect(table).ToContainTextAsync(E2EAuthHelper.AdminUser);

                // Szczegóły wpisu po rozwinięciu wiersza.
                var bootstrapRow = page.Locator("#audit-table tr", new PageLocatorOptions { HasTextString = "auth.bootstrap.admin_created" });
                await bootstrapRow.Locator(".el-table__expand-icon").ClickAsync();
                await Assertions.Expect(page.Locator(".audit-details-table").First).ToContainTextAsync("via");

                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "audit-log.png") });
                }

                // Filtr: tylko porażki (nie ma żadnej), więc pusta tabela.
                await page.Locator(".el-select", new PageLocatorOptions { Has = page.Locator("#audit-outcome") }).ClickAsync();
                await page.GetByRole(AriaRole.Option, new PageGetByRoleOptions { Name = "Failure", Exact = true }).ClickAsync();
                await Assertions.Expect(table).ToContainTextAsync("No audit events");

                // Diagnostyka i ręczna retencja.
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/diagnostics").ToString());
                await Assertions.Expect(page.Locator("#diagnostics-data")).ToContainTextAsync("Messages");
                await page.Locator("#diagnostics-run-retention").ClickAsync();
                await Assertions.Expect(page.Locator("#diagnostics-last-run")).ToContainTextAsync("manual");
                await page.Locator("#diagnostics-integrity").ClickAsync();
                await Assertions.Expect(page.Locator("#diagnostics-integrity-result")).ToContainTextAsync("Database check OK");

                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "diagnostics.png"), FullPage = true });
                }
            });
        }
    }
}
