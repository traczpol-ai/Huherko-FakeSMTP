using System;
using System.IO;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Tests.Server.Tls;
using Microsoft.Playwright;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// ADR-047: administrator wymienia certyfikat TLS w zakładce „TLS certificate”: wybiera PFX, wpisuje hasło, sprawdza
    /// plik (złe hasło = błąd), stosuje certyfikat i widzi go jako bieżący; potem usuwa go i wraca do samopodpisanego.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_TlsCertificate : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_TlsCertificate(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void Administrator_UploadsPfxInTlsCertificateTab()
        {
            string dataDir = Path.Combine(Path.GetTempPath(), "fakesmtp-e2e-tlsui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "appsettings.json"), "{}");
            using var cert = TlsTestCertificates.Rsa("localhost");
            byte[] pfx = TlsTestCertificates.Pfx(cert, E2ETests_TlsCertificate.PfxPassword);

            try
            {
                RunUITestAsync(nameof(Administrator_UploadsPfxInTlsCertificateTab), async (page, baseUrl, smtpPortNumber) =>
                {
                    string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");

                    await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/tls-certificate").ToString());
                    await Assertions.Expect(page.Locator("#tls-current-source")).ToContainTextAsync("self-signed");

                    await page.Locator("#tls-pfx-file").SetInputFilesAsync(new FilePayload { Name = "server.pfx", MimeType = "application/x-pkcs12", Buffer = pfx });
                    await page.Locator("#tls-pfx-password").FillAsync("zle-haslo");
                    await page.Locator("#tls-check").ClickAsync();
                    await Assertions.Expect(page.Locator("#tls-check-result")).ToContainTextAsync("password is incorrect");
                    await Assertions.Expect(page.Locator("#tls-apply")).ToBeDisabledAsync();

                    await page.Locator("#tls-pfx-password").FillAsync(E2ETests_TlsCertificate.PfxPassword);
                    await page.Locator("#tls-check").ClickAsync();
                    await Assertions.Expect(page.Locator("#tls-check-ok")).ToBeVisibleAsync();
                    await Assertions.Expect(page.Locator("#tls-check-thumbprint")).ToHaveTextAsync(cert.Thumbprint);

                    if (!string.IsNullOrEmpty(screenshotDir))
                    {
                        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(screenshotDir, "tls-certificate-check.png"), FullPage = true });
                    }

                    await page.Locator("#tls-apply").ClickAsync();
                    await Assertions.Expect(page.Locator("#tls-current-source")).ToContainTextAsync("uploaded in this panel");
                    await Assertions.Expect(page.Locator("#tls-current-thumbprint")).ToHaveTextAsync(cert.Thumbprint);
                    await Assertions.Expect(page.Locator("#tls-pfx-password")).ToHaveValueAsync("");

                    if (!string.IsNullOrEmpty(screenshotDir))
                    {
                        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(screenshotDir, "tls-certificate-uploaded.png"), FullPage = true });
                    }

                    // Usunięcie wgranego certyfikatu (okno potwierdzenia Element Plus).
                    await page.Locator("#tls-restore").ClickAsync();
                    await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Remove", Exact = true }).ClickAsync();
                    await Assertions.Expect(page.Locator("#tls-current-source")).ToContainTextAsync("self-signed");
                    await Assertions.Expect(page.Locator("#tls-restore")).ToHaveCountAsync(0);
                }, new UITestOptions { UserSettingsDir = dataDir });
            }
            finally
            {
                try
                {
                    Directory.Delete(dataDir, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
