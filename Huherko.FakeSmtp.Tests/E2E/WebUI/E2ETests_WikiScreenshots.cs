using System;
using System.Collections.Generic;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Security;
using Microsoft.Playwright;
using MimeKit;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    /// <summary>
    /// Takes the pictures of the wiki (Huherko.FakeSmtp/ClientApp/public/wiki). Not a regression test: it runs only when
    /// FAKESMTP_WIKI_SCREENSHOT_DIR is set (workflow "Wiki screenshots"). It starts the real program with invented data
    /// (addresses *.example only) and an English browser. The pictures must not contain any Polish text, so the generator
    /// also reads the text of every screen that it takes.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_WikiScreenshots : E2ETestsWebUIBase
    {
        public E2ETests_WikiScreenshots(ITestOutputHelper output) : base(output)
        {
        }

        private static readonly (string From, string To, string Subject, string Text)[] DemoMail =
        {
            ("Anna Carter <anna.carter@shop.example>", "orders@store.example", "Order #10482 confirmation", "Thank you for your order. It will ship within two business days."),
            ("Billing <billing@payments.example>", "orders@store.example", "Invoice INV-2026-0187", "Your invoice for December is attached. Payment is due in 14 days."),
            ("Security <no-reply@accounts.example>", "j.smith@store.example", "Reset your password", "Use the link below to choose a new password. It expires in one hour."),
            ("Newsletter <news@weekly.example>", "j.smith@store.example", "This week: 5 tips for testing e-mail", "Tip 1: always test with a local mail sink."),
            ("Support <support@helpdesk.example>", "orders@store.example", "Ticket #4471 has been updated", "An agent replied to your ticket. Open the ticket to read the answer."),
            ("James Brown <james.brown@partner.example>", "m.lee@store.example", "Meeting notes, Tuesday", "Attached are the notes from our Tuesday meeting."),
            ("Alerts <alerts@monitoring.example>", "ops@store.example", "[ALERT] Disk usage above 85%", "Server app-02 reports disk usage of 87%."),
            ("Carol White <carol.white@client.example>", "orders@store.example", "Question about delivery", "Hello, could you confirm the delivery date for my order?"),
            ("Welcome <welcome@service.example>", "m.lee@store.example", "Welcome to Service", "Your account has been created. Happy to have you on board."),
            ("Shipping <shipping@carrier.example>", "orders@store.example", "Your parcel is on its way", "Tracking number 1Z999AA10123456784. Estimated delivery: Friday."),
        };

        [Fact]
        public void GenerateWikiScreenshots()
        {
            string dir = Environment.GetEnvironmentVariable("FAKESMTP_WIKI_SCREENSHOT_DIR");
            if (string.IsNullOrEmpty(dir))
            {
                return; // normal test run: the generator does nothing
            }

            System.IO.Directory.CreateDirectory(dir);
            RunUITestAsync(nameof(GenerateWikiScreenshots), async (page, baseUrl, smtpPort) =>
            {
                var failures = new List<string>();
                // 1440x810 at 4/3 gives pictures of 1920x1080 (the size that the wiki expects) with readable text.
                BrowserNewContextOptions Screen(string storage = null) => new()
                {
                    ViewportSize = new ViewportSize { Width = 1440, Height = 810 },
                    DeviceScaleFactor = 4f / 3f,
                    Locale = "en-GB",
                    TimezoneId = "Europe/London",
                    ColorScheme = ColorScheme.Light,
                    StorageState = storage,
                };
                await using var context = await page.Context.Browser!.NewContextAsync(Screen(await page.Context.StorageStateAsync()));
                page = await context.NewPageAsync();
                page.SetDefaultTimeout(15000);
                var seedErrors = new List<string>();

                async Task Step(string name, Func<Task> body)
                {
                    try { await body(); output.WriteLine($"OK   {name}"); }
                    catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); output.WriteLine($"FAIL {name}: {ex}"); }
                }

                async Task ShotOf(IPage p, string file)
                {
                    await p.WaitForTimeoutAsync(900); // animations of dialogs and the end of loading
                    string text = await p.Locator("body").InnerTextAsync();
                    Match polish = Regex.Match(text, ".{0,20}[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ].{0,20}");
                    Assert.False(polish.Success, $"{file} shows Polish text: {polish.Value}");
                    await p.ScreenshotAsync(new PageScreenshotOptions { Path = System.IO.Path.Combine(dir, file) });
                }

                Task Shot(string file) => ShotOf(page, file);

                async Task Go(string hash, string waitFor, bool wide = false)
                {
                    // Screens with the message list and long dialogs need more room; the pictures keep the shape 16:9.
                    await page.SetViewportSizeAsync(wide ? 1920 : 1440, wide ? 1080 : 810);
                    await page.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#" + hash).ToString());
                    await page.ReloadAsync();
                    await page.Locator(waitFor).First.WaitForAsync();
                }

                // --- demo data ---
                var request = page.APIRequest;
                string xsrf = System.Linq.Enumerable.FirstOrDefault(await page.Context.CookiesAsync(), c => c.Name == "XSRF-TOKEN")?.Value ?? "";
                var xsrfHeaders = new Dictionary<string, string> { ["X-XSRF-TOKEN"] = xsrf };
                string root = E2EAuthHelper.Combine(baseUrl, "").ToString();
                async Task Post(string url, object body)
                {
                    var r = await request.PostAsync(root + url, new APIRequestContextOptions { DataObject = body, Headers = xsrfHeaders });
                    if (!r.Ok) seedErrors.Add($"POST {url}: {r.Status} {await r.TextAsync()}");
                }

                async Task Put(string url, object body)
                {
                    var r = await request.PutAsync(root + url, new APIRequestContextOptions { DataObject = body, Headers = xsrfHeaders });
                    if (!r.Ok) seedErrors.Add($"PUT {url}: {r.Status} {await r.TextAsync()}");
                }

                foreach (var m in DemoMail)
                {
                    using var smtp = CreateSmtpClientWithLogging();
                    smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
                    smtp.CheckCertificateRevocation = false;
                    var message = new MimeMessage();
                    message.From.Add(MailboxAddress.Parse(m.From));
                    message.To.Add(MailboxAddress.Parse(m.To));
                    message.Subject = m.Subject;
                    var body = new BodyBuilder { TextBody = m.Text, HtmlBody = $"<p>{m.Text}</p>" };
                    if (m.Subject.StartsWith("Invoice") || m.Subject.StartsWith("Meeting"))
                    {
                        body.Attachments.Add("document.pdf", System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 demo"), new ContentType("application", "pdf"));
                    }
                    message.Body = body.ToMessageBody();
                    smtp.Connect("localhost", smtpPort, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
                    smtp.Send(new MailKit.SendRequest(message));
                    smtp.Disconnect(true);
                }

                foreach (var (name, display) in new[] { ("anna.carter", "Anna Carter"), ("john.smith", "John Smith"), ("maria.lee", "Maria Lee") })
                {
                    await Post("api/admin/users", new { userName = name, displayName = display, role = "User", password = "Demo-Pass-2026-Xy!", confirmPassword = "Demo-Pass-2026-Xy!" });
                }

                var users = await request.GetAsync(root + "api/admin/users");
                Match john = Regex.Match(await users.TextAsync(), "\"id\":\"([^\"]+)\"[^{}]*\"userName\":\"john\\.smith\"");
                await Put($"api/admin/users/{john.Groups[1].Value}/access-rules", new { rules = new[] { new { type = "RECIPIENT_EMAIL", value = "orders@store.example" } } });

                await Post("api/admin/entra/tenants", new
                {
                    name = "Contoso Ltd",
                    tenantId = "11111111-2222-3333-4444-555555555555",
                    clientId = "66666666-7777-8888-9999-000000000000",
                    scopes = "openid profile email",
                    redirectUri = E2EAuthHelper.Combine(baseUrl, "api/auth/entra/callback").ToString(),
                    isEnabled = true,
                });

                foreach (var folder in new[] { "Orders", "Support", "Alerts" })
                {
                    await Post("api/mail/folders", new { name = folder });
                }

                // Wait until all messages are in the list.
                for (int i = 0; i < 50; i++)
                {
                    var list = await request.GetAsync(root + "api/messages?pageSize=50");
                    if ((await list.TextAsync()).Split("\"subject\"").Length - 1 >= DemoMail.Length) break;
                    await Task.Delay(200);
                }

                output.WriteLine("Seed errors: " + (seedErrors.Count == 0 ? "none" : string.Join(" | ", seedErrors)));

                // --- pictures ---
                await Step("login", async () =>
                {
                    await using var anon = await page.Context.Browser!.NewContextAsync(Screen());
                    var p = await anon.NewPageAsync();
                    await p.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                    await p.Locator("#login-username").WaitForAsync();
                    await ShotOf(p, "login.png");
                    await p.Locator("#login-about-link").ClickAsync();
                    await p.Locator("#about-dialog-content").WaitForAsync();
                    await ShotOf(p, "about.png");
                });

                await Step("messages", async () =>
                {
                    await Go("/messages", "tr.el-table__row:visible", wide: true);
                    await page.Locator("tr.el-table__row:visible").Nth(2).ClickAsync();
                    await page.Locator(".el-loading-mask").First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = 5000 }).ContinueWith(_ => { });
                    await page.WaitForTimeoutAsync(1500);
                    await Shot("messages.png");
                });

                await Step("folder-tree", async () =>
                {
                    await Go("/messages", "tr.el-table__row:visible", wide: true);
                    await Shot("folder-tree.png");
                });

                await Step("export", async () =>
                {
                    await Go("/messages", "tr.el-table__row:visible", wide: true);
                    await page.Locator(".exportmessagesbutton").ClickAsync();
                    await page.Locator("#export-format").WaitForAsync();
                    await Shot("export.png");
                });

                await Step("exportaccess", async () =>
                {
                    await Go("/export-access", "#settings-exportaccess-tab, .el-dialog");
                    await Shot("exportaccess.png");
                });

                await Step("apibrowser", async () =>
                {
                    await Go("/api-browser", ".apib-op");
                    await page.Locator(".apib-op", new PageLocatorOptions { HasTextRegex = new Regex("^\\s*GET\\s*/api/Messages\\s*$", RegexOptions.IgnoreCase) }).First.ClickAsync();
                    await Shot("apibrowser.png");
                });

                await Step("settings-sidebar", async () =>
                {
                    await Go("/listeners", ".el-dialog");
                    await Shot("settings-sidebar.png");
                });

                await Step("passkeys", async () =>
                {
                    await Go("/passkeys", ".el-dialog");
                    await Shot("passkeys.png");
                });

                await Step("entra-settings", async () =>
                {
                    await Go("/entra", ".el-dialog");
                    await Shot("entra-settings.png");
                });

                await Step("api-tokens-admin", async () =>
                {
                    await Go("/api-tokens", ".el-dialog");
                    await Shot("api-tokens-admin.png");
                });

                await Step("menu-access", async () =>
                {
                    await Go("/messages", "tr.el-table__row:visible", wide: true);
                    await page.Locator(".group-label", new PageLocatorOptions { HasTextString = "Access" }).HoverAsync();
                    await page.Locator("#menu-users").WaitForAsync();
                    await Shot("menu-access.png");
                });

                await Step("menu-monitoring", async () =>
                {
                    await Go("/messages", "tr.el-table__row:visible", wide: true);
                    await page.Locator(".group-label", new PageLocatorOptions { HasTextString = "Monitoring" }).HoverAsync();
                    await page.Locator("#menu-sessions").WaitForAsync();
                    await Shot("menu-monitoring.png");
                });

                await Step("new-user-entra", async () =>
                {
                    await Go("/users", "#useradmin-new", wide: true);
                    await page.Locator("#useradmin-new").ClickAsync();
                    await page.Locator("#ua-username").FillAsync("emma.jones");
                    await page.Locator("#ua-displayname").FillAsync("Emma Jones");
                    await page.Locator("label.el-radio", new PageLocatorOptions { HasTextString = "Microsoft Entra ID" }).ClickAsync();
                    await page.Locator(".el-select", new PageLocatorOptions { Has = page.Locator("#ua-entratenant") }).ClickAsync();
                    await page.Locator(".el-select-dropdown__item:visible", new PageLocatorOptions { HasTextString = "Contoso" }).First.ClickAsync();
                    await page.Locator("#ua-entraupn").FillAsync("emma.jones@contoso.example");
                    await Shot("new-user-entra.png");
                });

                await Step("access-rules", async () =>
                {
                    await Go("/users", "#useradmin-new");
                    var row = page.Locator("tr.el-table__row:visible", new PageLocatorOptions { HasTextString = "john.smith" });
                    await row.Locator(".useradmin-rules").ClickAsync();
                    await page.Locator("#acl-preview").ClickAsync();
                    await page.Locator("#acl-preview-total").WaitForAsync();
                    await Shot("access-rules.png");
                });

                await Step("tls-certificate", async () =>
                {
                    await Go("/tls-certificate", ".el-dialog");
                    await Shot("tls-certificate.png");
                });

                await Step("diagnostics", async () =>
                {
                    await Go("/diagnostics", "#diagnostics-warnings");
                    await Shot("diagnostics.png");
                });

                await Step("wiki", async () =>
                {
                    await Go("/wiki/relay-rules", "article.wiki-article");
                    await Shot("wiki.png");
                });

                await Step("branding", async () =>
                {
                    await Put("api/admin/branding/name", new { instanceName = "Acme Mail Sandbox" });
                    await Go("/branding", ".el-dialog");
                    await Shot("branding.png");
                });

                await Step("branding-login", async () =>
                {
                    await using var anon = await page.Context.Browser!.NewContextAsync(Screen());
                    var p = await anon.NewPageAsync();
                    await p.GotoAsync(E2EAuthHelper.Combine(baseUrl, "#/login").ToString());
                    await p.Locator("#login-username").WaitForAsync();
                    await ShotOf(p, "branding-login.png");
                });

                Assert.True(failures.Count == 0, "Screenshot steps failed:\n" + string.Join("\n", failures) + "\nSeed errors: " + string.Join(" | ", seedErrors));
            }, new UITestOptions
            {
                UserSettingsDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wiki-shots-" + Guid.NewGuid().ToString("N")),
            });
        }
    }
}
