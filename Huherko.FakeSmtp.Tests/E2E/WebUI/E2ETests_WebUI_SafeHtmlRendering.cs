using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Playwright;
using MimeKit;
using Huherko.FakeSmtp.Tests.E2E.WebUI.PageModel;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Etap 10c (ADR-011, ADR-029): niezaufany HTML w prawdziwej przeglądarce. Wiadomość zawiera &lt;script&gt;,
    /// &lt;iframe&gt;, &lt;img src=http://...&gt; i url(http://...) wskazujące na lokalny serwer HTTP, który liczy żądania.
    /// Użytkownik: brak żądań do serwera zewnętrznego, skrypt się nie wykonał, brak ramki w ramce, obraz cid: jest
    /// widoczny, ostrzeżenie bez przycisku wyłączenia. Administrator: przycisk jest, po wyłączeniu sanitizacji zdalne
    /// obrazy się ładują, ale skrypt nadal nie działa (sandbox).
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WebUI_SafeHtmlRendering : E2ETestsWebUIBase
    {
        private const string TempPassword = "Tymczasowe-Haslo-Szare-26";
        private const string OwnPassword = "Wlasne-Haslo-Granatowe-Nowe7";

        // PNG 1x1
        private static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        public E2ETests_WebUI_SafeHtmlRendering(ITestOutputHelper output) : base(output)
        {
        }

        /// <summary>Minimalny serwer HTTP na 127.0.0.1, który zapisuje ścieżki żądań i odpowiada obrazem PNG.</summary>
        private sealed class RequestRecorder : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly CancellationTokenSource cts = new CancellationTokenSource();
            public ConcurrentQueue<string> Requests { get; } = new ConcurrentQueue<string>();
            public int Port { get; }

            public RequestRecorder()
            {
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoop);
            }

            private async Task AcceptLoop()
            {
                while (!cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync(cts.Token);
                    }
                    catch
                    {
                        return;
                    }

                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buffer = new byte[8192];
                            int read = await stream.ReadAsync(buffer);
                            var firstLine = System.Text.Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
                            Requests.Enqueue(firstLine);
                            var header = System.Text.Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {Png.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(header);
                            await stream.WriteAsync(Png);
                        }
                    });
                }
            }

            public void Dispose()
            {
                cts.Cancel();
                listener.Stop();
            }
        }

        private static string DangerousHtml(int port) =>
            "<html><head><style>.bg{background-image:url(http://127.0.0.1:" + port + "/css-url.png);height:10px}</style></head><body>" +
            "<p id=\"visible-text\">Visible newsletter text</p>" +
            "<script>document.body.setAttribute('data-pwned','1');new Image().src='http://127.0.0.1:" + port + "/script.png';</script>" +
            "<iframe id=\"nested-frame\" src=\"http://127.0.0.1:" + port + "/frame.html\"></iframe>" +
            "<img id=\"remote-img\" src=\"http://127.0.0.1:" + port + "/img.png\">" +
            "<div class=\"bg\" style=\"background:url(http://127.0.0.1:" + port + "/inline-url.png)\">bg</div>" +
            "<img id=\"cid-img\" src=\"cid:logo\" onerror=\"document.body.setAttribute('data-pwned','2')\">" +
            "<a id=\"link\" href=\"https://example.com/confirm\">Confirm</a>" +
            "</body></html>";

        private static void Send(int smtpPort, string to, string subject, string html)
        {
            using var smtp = new SmtpClient();
            smtp.ServerCertificateValidationCallback = GetCertvalidationCallbackHandler();
            smtp.CheckCertificateRevocation = false;
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("sender@sender.example"));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            var body = new BodyBuilder { HtmlBody = html };
            var logo = body.LinkedResources.Add("logo.png", Png, new ContentType("image", "png"));
            logo.ContentId = "logo";
            message.Body = body.ToMessageBody();
            smtp.Connect("localhost", smtpPort, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
        }

        private static async Task<IFrame> OpenHtmlView(IPage page, string subject)
        {
            var list = page.Locator(".messagelist").First;
            await Assertions.Expect(list).ToContainTextAsync(subject, new LocatorAssertionsToContainTextOptions { Timeout = 15000 });
            await list.Locator("tr", new LocatorLocatorOptions { HasTextString = subject }).First.ClickAsync();
            var view = new MessageView(page);
            await view.ClickHtmlTabAsync();
            await view.WaitForHtmlFrameAsync();
            var frame = MessageView.MessageFrame(page);
            await Assertions.Expect(frame.Locator("#visible-text")).ToHaveTextAsync("Visible newsletter text", new LocatorAssertionsToHaveTextOptions { Timeout = 15000 });
            return (await (await MessageView.MessageFrameElement(page).ElementHandleAsync())!.ContentFrameAsync())!;
        }

        private static async Task AssertFrameIsSandboxed(IPage page)
        {
            var sandbox = await MessageView.MessageFrameElement(page).GetAttributeAsync("sandbox");
            Assert.NotNull(sandbox);
            Assert.DoesNotContain("allow-scripts", sandbox);
            Assert.DoesNotContain("allow-same-origin", sandbox);

            // The host page around it runs no scripts either.
            Assert.DoesNotContain("allow-scripts", await page.Locator("iframe.htmlview").GetAttributeAsync("sandbox"));
        }

        [Fact]
        public void UntrustedHtml_ForUser_IsSanitised_AndLoadsNothingRemote()
        {
            RunUITestAsync(nameof(UntrustedHtml_ForUser_IsSanitised_AndLoadsNothingRemote), async (page, baseUrl, smtpPortNumber) =>
            {
                using var recorder = new RequestRecorder();
                var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(baseUrl);
                var created = await admin.PostAsJsonAsync("api/admin/users",
                    new { userName = "hana", role = "User", password = TempPassword, confirmPassword = TempPassword });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var userId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
                await E2EAuthHelper.SetRecipientRulesAsync(admin, userId, "hana@example.com");

                string subject = "html-" + Guid.NewGuid().ToString("N")[..8];
                Send(smtpPortNumber, "hana@example.com", subject, DangerousHtml(recorder.Port));

                await using var userContext = await page.Context.Browser!.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true });
                var userPage = await userContext.NewPageAsync();
                await userPage.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                await userPage.Locator("#login-username").FillAsync("hana");
                await userPage.Locator("#login-password").FillAsync(TempPassword);
                await userPage.Locator("#login-submit").ClickAsync();
                await userPage.WaitForURLAsync(new Regex("#/change-password"));
                await userPage.Locator("#cp-current").FillAsync(TempPassword);
                await userPage.Locator("#cp-new").FillAsync(OwnPassword);
                await userPage.Locator("#cp-confirm").FillAsync(OwnPassword);
                await userPage.Locator("#cp-submit").ClickAsync();
                await Assertions.Expect(userPage.Locator("#maintabs")).ToBeVisibleAsync();

                var frame = await OpenHtmlView(userPage, subject);
                await AssertFrameIsSandboxed(userPage);

                // Ostrzeżenie o sanitizacji bez przycisku wyłączenia (tylko Administrator).
                var warning = userPage.Locator(".el-alert--warning", new PageLocatorOptions { HasTextString = "Message HTML was sanitized" });
                await Assertions.Expect(warning).ToBeVisibleAsync();
                await Assertions.Expect(warning.Locator("button", new LocatorLocatorOptions { HasTextString = "Disable" })).ToHaveCountAsync(0);

                // Obraz cid: z tej samej wiadomości działa (wymaga ciasteczka sesji z ramki sandbox).
                await Assertions.Expect(MessageView.MessageFrame(userPage).Locator("#cid-img")).ToBeVisibleAsync();
                int cidWidth = await frame.Locator("#cid-img").EvaluateAsync<int>("img => img.naturalWidth");
                Assert.Equal(1, cidWidth);

                // Brak skryptu, ramki, zdalnych obrazów i url().
                Assert.Equal(0, await frame.Locator("script").CountAsync());
                Assert.Equal(0, await frame.Locator("iframe").CountAsync());
                Assert.Null(await frame.Locator("body").GetAttributeAsync("data-pwned"));
                Assert.Null(await frame.Locator("#remote-img").GetAttributeAsync("src"));
                Assert.DoesNotContain("127.0.0.1:" + recorder.Port, await frame.ContentAsync());

                // Link zostaje (otwiera się w nowej karcie).
                Assert.Equal("https://example.com/confirm", await frame.Locator("#link").GetAttributeAsync("href"));

                await userPage.WaitForTimeoutAsync(1000);
                Assert.Empty(recorder.Requests);

                string screenshotDir = Environment.GetEnvironmentVariable("FAKESMTP_E2E_SCREENSHOT_DIR");
                if (!string.IsNullOrEmpty(screenshotDir))
                {
                    await userPage.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(screenshotDir, "sanitized-html-user.png") });
                }

                // API: użytkownik nie może poprosić o oryginał.
                var messages = await userPage.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, "api/messages?pageSize=10").ToString());
                var id = JsonDocument.Parse(await messages.TextAsync()).RootElement.GetProperty("results")[0].GetProperty("id").GetString();
                var raw = await userPage.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, $"api/messages/{id}/html?sanitize=false").ToString());
                Assert.Equal(403, raw.Status);
                var html = await userPage.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, $"api/messages/{id}/html").ToString());
                Assert.Equal(200, html.Status);
                Assert.Contains("sandbox", html.Headers["content-security-policy"]);
                Assert.Equal("nosniff", html.Headers["x-content-type-options"]);

                // Podgląd części (messagepartpreview.vue): obraz w iframe z sandbox ładuje się z ciasteczkiem sesji,
                // bo nawigację ramki inicjuje strona aplikacji.
                var details = JsonDocument.Parse(await (await userPage.APIRequest.GetAsync(E2EAuthHelper.Combine(baseUrl, $"api/messages/{id}").ToString())).TextAsync());
                string partId = FindPartId(details.RootElement, "logo");
                Assert.NotNull(partId);
                await userPage.EvaluateAsync(@"url => { const f = document.createElement('iframe'); f.id = 'part-preview-test';
                    f.setAttribute('sandbox', ''); f.src = url; document.body.appendChild(f); }",
                    $"api/Messages/{id}/part/{Uri.EscapeDataString(partId)}/content?download=false");
                var previewFrame = userPage.FrameLocator("#part-preview-test");
                await Assertions.Expect(previewFrame.Locator("img")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = 10000 });
                Assert.Equal(1, await previewFrame.Locator("img").EvaluateAsync<int>("img => img.naturalWidth"));
            });
        }

        private static string FindPartId(JsonElement element, string contentId)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("contentId", out var cid) && cid.ValueKind == JsonValueKind.String && cid.GetString() == contentId
                    && element.TryGetProperty("id", out var partId))
                {
                    return partId.GetString();
                }

                foreach (var property in element.EnumerateObject())
                {
                    var found = FindPartId(property.Value, contentId);
                    if (found != null) return found;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    var found = FindPartId(item, contentId);
                    if (found != null) return found;
                }
            }

            return null;
        }

        [Fact]
        public void UntrustedHtml_ForAdministrator_CanBeShownUnsanitised_ButScriptsNeverRun()
        {
            RunUITestAsync(nameof(UntrustedHtml_ForAdministrator_CanBeShownUnsanitised_ButScriptsNeverRun), async (page, baseUrl, smtpPortNumber) =>
            {
                using var recorder = new RequestRecorder();
                string subject = "html-admin-" + Guid.NewGuid().ToString("N")[..8];
                Send(smtpPortNumber, "anyone@example.com", subject, DangerousHtml(recorder.Port));

                await page.GotoAsync(baseUrl.ToString());
                var frame = await OpenHtmlView(page, subject);
                await AssertFrameIsSandboxed(page);
                await page.WaitForTimeoutAsync(1000);
                Assert.Empty(recorder.Requests);

                var warning = page.Locator(".el-alert--warning", new PageLocatorOptions { HasTextString = "Message HTML was sanitized" });
                await Assertions.Expect(warning).ToBeVisibleAsync();
                await warning.Locator("button", new LocatorLocatorOptions { HasTextString = "Disable" }).ClickAsync();
                await Assertions.Expect(warning).ToHaveCountAsync(0);

                // Oryginał: zdalny obraz się ładuje (to jest "DANGER"), ale skrypt i zagnieżdżona ramka nie działają.
                var frameLocator = MessageView.MessageFrame(page);
                await Assertions.Expect(frameLocator.Locator("#remote-img")).ToHaveAttributeAsync("src", new Regex("img.png"));
                for (int i = 0; i < 50 && !recorder.Requests.Any(r => r.Contains("/img.png")); i++)
                {
                    await page.WaitForTimeoutAsync(200);
                }

                Assert.Contains(recorder.Requests, r => r.Contains("/img.png"));
                frame = (await (await MessageView.MessageFrameElement(page).ElementHandleAsync())!.ContentFrameAsync())!;
                Assert.Null(await frame.Locator("body").GetAttributeAsync("data-pwned"));
                Assert.DoesNotContain(recorder.Requests, r => r.Contains("/script.png") || r.Contains("/frame.html"));
                await AssertFrameIsSandboxed(page);
            });
        }
    }
}
