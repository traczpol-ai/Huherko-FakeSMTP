using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>O2 (ADR-042): użytkownik tworzy token API w menu, token działa w API, po unieważnieniu przestaje.</summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_ApiTokens : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_ApiTokens(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void User_CreatesTokenOnce_UsesIt_AndRevokesIt()
        {
            RunUITestAsync(nameof(User_CreatesTokenOnce_UsesIt_AndRevokesIt), async (page, baseUrl, smtpPortNumber) =>
            {
                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");

                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/messages").ToString());
                await Assertions.Expect(page.Locator("#maintabs")).ToBeVisibleAsync();
                await page.Locator(".el-header .el-dropdown .el-button").ClickAsync();
                await page.Locator("#apitokens-menuitem").ClickAsync();
                var dialog = page.Locator("#apitokens-dialog");
                await Assertions.Expect(dialog).ToBeVisibleAsync();

                await page.Locator("#apitokens-name").FillAsync("ui token");
                await page.Locator("#apitokens-create").ClickAsync();
                var value = page.Locator("#apitokens-value");
                await Assertions.Expect(value).ToHaveValueAsync(new Regex("^fakesmtp_[0-9a-f]{8}_"));
                string token = await value.InputValueAsync();
                await Assertions.Expect(dialog.Locator(".apitokens-table")).ToContainTextAsync("ui token");
                await Assertions.Expect(dialog.Locator(".apitokens-table")).ToContainTextAsync("active");

                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "api-tokens.png") });
                }

                using var api = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = E2EAuthHelper.Combine(baseUrl, "") };
                api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                (await api.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.OK);

                await dialog.Locator(".apitokens-revoke").First.ClickAsync();
                await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Revoke", Exact = true }).Last.ClickAsync();
                await Assertions.Expect(dialog.Locator(".apitokens-table")).ToContainTextAsync("revoked");
                (await api.GetAsync("api/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

                // Po ponownym otwarciu okna tokenu już nie widać.
                await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true }).Last.ClickAsync();
                await page.Locator(".el-header .el-dropdown .el-button").ClickAsync();
                await page.Locator("#apitokens-menuitem").ClickAsync();
                await Assertions.Expect(page.Locator("#apitokens-dialog .apitokens-table")).ToContainTextAsync("ui token");
                await Assertions.Expect(page.Locator("#apitokens-value")).ToHaveCountAsync(0);
            });
        }
    }
}
