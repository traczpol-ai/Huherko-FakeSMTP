using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 16 (ADR-044): nazwa Huherko FakeSMTP i nowe logo na stronie logowania i w nagłówku,
    /// atrybucja smtp4dev oraz pełny tekst licencji BSD 3-Clause w oknie "About".
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_Branding : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_Branding(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void LoginPage_ShowsProductNameAndAttribution()
        {
            RunUITestAsync(nameof(LoginPage_ShowsProductNameAndAttribution), async (page, baseUrl, smtpPortNumber) =>
            {
                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");

                await E2EAuthHelper.EnsureAdminAsync(page.APIRequest, baseUrl);
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                await Assertions.Expect(page.Locator("#login-username")).ToBeVisibleAsync();
                await Assertions.Expect(page).ToHaveTitleAsync("Huherko FakeSMTP");
                await Assertions.Expect(page.Locator(".login-header img.logo")).ToHaveAttributeAsync("src", "./logo.svg");
                await Assertions.Expect(page.Locator("#login-attribution")).ToContainTextAsync("smtp4dev (BSD 3-Clause)");
                await Shot(page, screenshotDir, "login-page.png");

                await page.Locator("#login-about-link").ClickAsync();
                await AssertAboutDialog(page);
                await Shot(page, screenshotDir, "about-dialog-login.png");
            }, new UITestOptions { SkipLogin = true });
        }

        [Fact]
        public void Header_ShowsLogoAndAboutDialog()
        {
            RunUITestAsync(nameof(Header_ShowsLogoAndAboutDialog), async (page, baseUrl, smtpPortNumber) =>
            {
                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");

                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/messages").ToString());
                await Assertions.Expect(page.Locator("#maintabs")).ToBeVisibleAsync();
                var logo = page.Locator(".el-header img.logo");
                await Assertions.Expect(logo).ToHaveAttributeAsync("alt", "Huherko FakeSMTP");
                await Assertions.Expect(logo).ToHaveAttributeAsync("src", new Regex(@"^\./logo(-dark)?\.svg$"));
                await Assertions.Expect(page.Locator("img[src$='.png'].logo")).ToHaveCountAsync(0);
                await Shot(page, screenshotDir, "header.png");

                await page.Locator(".el-header .el-dropdown .el-button").ClickAsync();
                await page.Locator("#about-menuitem").ClickAsync();
                await AssertAboutDialog(page);
                await Shot(page, screenshotDir, "about-dialog.png");
            });
        }

        private static async Task AssertAboutDialog(IPage page)
        {
            var dialog = page.Locator("#about-dialog");
            await Assertions.Expect(dialog).ToBeVisibleAsync();
            await Assertions.Expect(dialog).ToContainTextAsync("O programie Huherko FakeSMTP");
            await Assertions.Expect(page.Locator("#about-attribution")).ToContainTextAsync("smtp4dev");
            await Assertions.Expect(page.Locator("#about-attribution")).ToContainTextAsync("BSD 3-Clause");
            await Assertions.Expect(page.Locator("#about-license")).ToContainTextAsync("Copyright (c) 2009-2018, smtp4dev project contributors");
            await Assertions.Expect(page.Locator("#about-license")).ToContainTextAsync("Neither the name of smtp4dev nor the names of its");
        }

        private static async Task Shot(IPage page, string dir, string name)
        {
            if (!string.IsNullOrEmpty(dir))
            {
                await page.WaitForTimeoutAsync(500); // koniec animacji okna dialogowego
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(dir, name) });
            }
        }
    }
}
