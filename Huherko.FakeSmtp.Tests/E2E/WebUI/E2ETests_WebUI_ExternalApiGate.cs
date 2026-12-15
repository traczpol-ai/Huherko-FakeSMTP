using Microsoft.Playwright;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// ADR-083: przy włączonej bramce panel w prawdziwej przeglądarce działa na sesji cookie (przeglądarka dodaje
    /// Sec-Fetch-Site), a ta sama sesja użyta jako zwykły klient HTTP (API Playwrighta, bez tego nagłówka) dostaje 401.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_ExternalApiGate : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_ExternalApiGate(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void Panel_WorksInTheBrowser_WhileTheSameSessionIsRefusedAsAnExternalClient()
        {
            var options = new UITestOptions();
            options.EnvironmentVariables["ServerOptions__RequireApiTokenForExternalClients"] = "true";
            RunUITestAsync(nameof(Panel_WorksInTheBrowser_WhileTheSameSessionIsRefusedAsAnExternalClient), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/messages").ToString());
                await Assertions.Expect(page.Locator("#maintabs")).ToBeVisibleAsync();

                // API Browser (w panelu) czyta opis API i wysyła żądania na sesji użytkownika.
                var apiCall = await page.EvaluateAsync<int>("async () => (await fetch('api/messages', { credentials: 'same-origin' })).status");
                Assert.Equal(200, apiCall);

                var external = await page.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, "api/messages").ToString());
                Assert.Equal(401, external.Status);
            }, options);
        }
    }
}
