using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>Etap 3c: strona logowania SPA, link do /setup, błędne hasło, logowanie i wylogowanie.</summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_Login : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_Login(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void LoginPage_GuardsUi_ShowsSetupLink_RejectsBadPassword_LogsInAndOut()
        {
            RunUITestAsync(nameof(LoginPage_GuardsUi_ShowsSetupLink_RejectsBadPassword_LogsInAndOut), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/messages").ToString());
                await page.WaitForURLAsync(new Regex("#/login"));
                Assert.Equal(0, await page.Locator("#maintabs").CountAsync());
                await Assertions.Expect(page.Locator("#setup-link")).ToBeVisibleAsync();

                await E2EAuthHelper.EnsureAdminAsync(page.APIRequest, baseUrl);
                await page.ReloadAsync();
                await page.WaitForURLAsync(new Regex("#/login"));
                await Assertions.Expect(page.Locator("#login-username")).ToBeVisibleAsync();
                await Assertions.Expect(page.Locator("#setup-link")).ToHaveCountAsync(0);

                await page.Locator("#login-username").FillAsync(E2EAuthHelper.AdminUser);
                await page.Locator("#login-password").FillAsync("definitely-wrong-password");
                await page.Locator("#login-submit").ClickAsync();
                await Assertions.Expect(page.Locator(".login-error")).ToBeVisibleAsync();
                Assert.Equal(0, await page.Locator("#maintabs").CountAsync());

                await page.Locator("#login-password").FillAsync(E2EAuthHelper.AdminPassword);
                await page.Locator("#login-submit").ClickAsync();
                await Assertions.Expect(page.Locator("#maintabs")).ToBeVisibleAsync();
                await page.WaitForURLAsync(new Regex("#/messages"));

                // Wylogowanie z menu wraca do strony logowania, a API odrzuca dalsze żądania.
                await page.Locator(".el-header .el-dropdown .el-button").ClickAsync();
                await page.Locator("#logout-menuitem").ClickAsync();
                await page.WaitForURLAsync(new Regex("#/login"));
                await Assertions.Expect(page.Locator("#login-username")).ToBeVisibleAsync();

                var api = await page.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, "api/messages").ToString());
                Assert.Equal(401, api.Status);
            }, new UITestOptions { SkipLogin = true });
        }
    }
}
