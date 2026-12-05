using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 4: administrator zakłada użytkownika w zakładce Users; zwykły użytkownik po wymuszonej zmianie
    /// hasła nie widzi zakładek administracyjnych ani ustawień serwera.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_AdminUsers : E2ETestsWebUIBase
    {
        private const string TempPassword = "Tymczasowe-Haslo-Zolte-26";
        private const string OwnPassword = "Wlasne-Haslo-Fioletowe-Nowe9";

        public E2ETests_WebUI_AdminUsers(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void Administrator_CreatesUserInUi_UserSeesNoAdminTabs()
        {
            RunUITestAsync(nameof(Administrator_CreatesUserInUi_UserSeesNoAdminTabs), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/users").ToString());
                await Assertions.Expect(page.Locator("#useradmin-table")).ToBeVisibleAsync();
                await Assertions.Expect(page.Locator("#useradmin-table")).ToContainTextAsync(E2EAuthHelper.AdminUser);

                await page.Locator("#useradmin-new").ClickAsync();
                await page.Locator("#ua-username").FillAsync("carol");
                await page.Locator("#ua-displayname").FillAsync("Carol");
                await page.Locator("#ua-password").FillAsync(TempPassword);
                await page.Locator("#ua-confirm").FillAsync("Inne-Haslo-Nie-Pasuje-1");
                await page.Locator("#ua-submit").ClickAsync();
                await Assertions.Expect(page.Locator(".useradmin-dialog-error").First).ToBeVisibleAsync();

                await page.Locator("#ua-confirm").FillAsync(TempPassword);
                await page.Locator("#ua-submit").ClickAsync();
                await Assertions.Expect(page.Locator("#useradmin-table")).ToContainTextAsync("carol");
                await Assertions.Expect(page.Locator("#useradmin-table")).ToContainTextAsync("Must change password");
                Assert.DoesNotContain(TempPassword, await page.ContentAsync());

                // Nowy kontekst przeglądarki: zwykły użytkownik.
                await using var userContext = await page.Context.Browser!.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true });
                var userPage = await userContext.NewPageAsync();
                await userPage.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                await userPage.Locator("#login-username").FillAsync("carol");
                await userPage.Locator("#login-password").FillAsync(TempPassword);
                await userPage.Locator("#login-submit").ClickAsync();
                await userPage.WaitForURLAsync(new Regex("#/change-password"));
                await userPage.Locator("#cp-current").FillAsync(TempPassword);
                await userPage.Locator("#cp-new").FillAsync(OwnPassword);
                await userPage.Locator("#cp-confirm").FillAsync(OwnPassword);
                await userPage.Locator("#cp-submit").ClickAsync();
                await Assertions.Expect(userPage.Locator("#maintabs")).ToBeVisibleAsync();

                await Assertions.Expect(userPage.Locator("#users-tab-label")).ToHaveCountAsync(0);
                await Assertions.Expect(userPage.Locator("#maintabs .el-tabs__item", new PageLocatorOptions { HasTextString = "Sessions" })).ToHaveCountAsync(0);
                await Assertions.Expect(userPage.Locator("#maintabs .el-tabs__item", new PageLocatorOptions { HasTextString = "Server Log" })).ToHaveCountAsync(0);
                await Assertions.Expect(userPage.Locator("button[title='Settings']")).ToHaveCountAsync(0);

                // Bezpośredni adres zakładki administracyjnej nie otwiera panelu, a API odmawia.
                await userPage.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/users").ToString());
                await Assertions.Expect(userPage.Locator("#useradmin-table")).ToHaveCountAsync(0);
                var api = await userPage.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, "api/admin/users").ToString());
                Assert.Equal(403, api.Status);
            });
        }
    }
}
