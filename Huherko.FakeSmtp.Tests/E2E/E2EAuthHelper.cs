using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Etap 3c: Web UI i API wymagają logowania. Helper zakłada pierwszego administratora przez /setup
    /// (żądanie z localhost) i loguje się przez /api/account/login, dla Playwright i dla HttpClient.
    /// </summary>
    public static class E2EAuthHelper
    {
        public const string AdminUser = "e2eadmin";
        public const string AdminPassword = "E2E-Admin-Pass-2026!";

        private static readonly Regex AntiforgeryField =
            new("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"", RegexOptions.Compiled);

        public static Uri Combine(Uri baseUrl, string relative)
        {
            string b = baseUrl.ToString();
            return new Uri((b.EndsWith("/") ? b : b + "/") + relative);
        }

        /// <summary>Zakłada administratora (jeśli bootstrap jest otwarty) i loguje kontekst przeglądarki strony.</summary>
        public static async Task SetupAdminAndLoginAsync(IPage page, Uri baseUrl,
            string userName = AdminUser, string password = AdminPassword)
        {
            // Testy z TestPath (np. "/" przy BasePath "/fakesmtp") startują od adresu, który przekierowuje
            // do właściwej ścieżki aplikacji; /setup i /api leżą pod tą ścieżką.
            Uri appBase = await ResolveAppBaseAsync(page.APIRequest, baseUrl);
            await EnsureAdminAsync(page.APIRequest, appBase, userName, password);
            await LoginAsync(page, appBase, userName, password);
        }

        public static async Task<Uri> ResolveAppBaseAsync(IAPIRequestContext request, Uri baseUrl)
        {
            IAPIResponse root = await request.GetAsync(baseUrl.ToString());
            return AppBaseFrom(new Uri(root.Url));
        }

        private static Uri AppBaseFrom(Uri finalUrl)
        {
            var builder = new UriBuilder(finalUrl) { Query = string.Empty, Fragment = string.Empty };
            if (builder.Path.EndsWith("index.html", StringComparison.OrdinalIgnoreCase))
            {
                builder.Path = builder.Path.Substring(0, builder.Path.Length - "index.html".Length);
            }

            if (!builder.Path.EndsWith("/"))
            {
                builder.Path += "/";
            }

            return builder.Uri;
        }

        public static async Task EnsureAdminAsync(IAPIRequestContext request, Uri baseUrl,
            string userName = AdminUser, string password = AdminPassword)
        {
            IAPIResponse setup = await request.GetAsync(Combine(baseUrl, "setup").ToString());
            if (setup.Status == 404)
            {
                return; // bootstrap już zamknięty
            }

            string html = await setup.TextAsync();
            string token = AntiforgeryField.Match(html).Groups[1].Value;
            IAPIResponse created = await request.PostAsync(Combine(baseUrl, "setup").ToString(), new APIRequestContextOptions
            {
                Form = MakeForm(request, new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
                    ["login"] = userName,
                    ["password"] = password,
                    ["confirmPassword"] = password,
                }),
            });

            if (created.Status != 200)
            {
                throw new InvalidOperationException($"E2E: /setup zwrócił {created.Status}: {await created.TextAsync()}");
            }
        }

        private static IFormData MakeForm(IAPIRequestContext request, IDictionary<string, string> values)
        {
            IFormData form = request.CreateFormData();
            foreach (var kv in values)
            {
                form.Set(kv.Key, kv.Value);
            }

            return form;
        }

        public static async Task LoginAsync(IPage page, Uri baseUrl, string userName = AdminUser, string password = AdminPassword)
        {
            IAPIRequestContext request = page.APIRequest;
            await request.GetAsync(Combine(baseUrl, "api/account/me").ToString());
            string xsrf = (await page.Context.CookiesAsync()).First(c => c.Name == "XSRF-TOKEN").Value;

            IAPIResponse login = await request.PostAsync(Combine(baseUrl, "api/account/login").ToString(), new APIRequestContextOptions
            {
                DataObject = new { userName, password },
                Headers = new Dictionary<string, string> { ["X-XSRF-TOKEN"] = xsrf },
            });

            if (login.Status != 200)
            {
                throw new InvalidOperationException($"E2E: logowanie zwróciło {login.Status}: {await login.TextAsync()}");
            }
        }

        /// <summary>HttpClient z cookie sesji i nagłówkiem antiforgery, zalogowany jako administrator E2E.</summary>
        public static async Task<(HttpClient client, CookieContainer cookies)> CreateAuthenticatedHttpClientAsync(Uri baseUrl,
            string userName = AdminUser, string password = AdminPassword)
        {
            var cookies = new CookieContainer();
            var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies, UseCookies = true })
            {
                BaseAddress = new Uri(Combine(baseUrl, "").ToString()),
            };

            await EnsureAdminAsync(client, baseUrl, userName, password);
            await LoginAsync(client, cookies, baseUrl, userName, password);
            return (client, cookies);
        }

        public static async Task EnsureAdminAsync(HttpClient client, Uri baseUrl, string userName = AdminUser,
            string password = AdminPassword)
        {
            HttpResponseMessage setup = await client.GetAsync(Combine(baseUrl, "setup"));
            if (setup.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            string token = AntiforgeryField.Match(await setup.Content.ReadAsStringAsync()).Groups[1].Value;
            HttpResponseMessage created = await client.PostAsync(Combine(baseUrl, "setup"), new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
                    ["login"] = userName,
                    ["password"] = password,
                    ["confirmPassword"] = password,
                }));
            if (created.StatusCode != HttpStatusCode.OK)
            {
                throw new InvalidOperationException($"E2E: /setup zwrócił {(int)created.StatusCode}");
            }
        }

        public static async Task<HttpResponseMessage> TryLoginAsync(HttpClient client, CookieContainer cookies, Uri baseUrl,
            string userName, string password, bool sendAntiforgery = true)
        {
            await client.GetAsync(Combine(baseUrl, "api/account/me"));
            var request = new HttpRequestMessage(HttpMethod.Post, Combine(baseUrl, "api/account/login"))
            {
                Content = JsonContent.Create(new { userName, password }),
            };
            if (sendAntiforgery)
            {
                request.Headers.Add("X-XSRF-TOKEN", GetXsrf(cookies, baseUrl));
            }

            return await client.SendAsync(request);
        }

        public static async Task LoginAsync(HttpClient client, CookieContainer cookies, Uri baseUrl,
            string userName = AdminUser, string password = AdminPassword)
        {
            HttpResponseMessage login = await TryLoginAsync(client, cookies, baseUrl, userName, password);
            if (login.StatusCode != HttpStatusCode.OK)
            {
                throw new InvalidOperationException($"E2E: logowanie zwróciło {(int)login.StatusCode}");
            }

            // Token po zalogowaniu jest związany z użytkownikiem; dokładamy go do każdego żądania.
            client.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
            client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", GetXsrf(cookies, baseUrl));
        }

        /// <summary>
        /// Etap 10a: ustawia reguły RECIPIENT_EMAIL użytkownika przez API administratora (zastępuje wszystkie jego
        /// reguły). Wcześniej E2E zapisywały reguły wprost do pliku bazy procesu.
        /// </summary>
        public static async Task SetRecipientRulesAsync(HttpClient admin, Guid userId, params string[] addresses)
        {
            HttpResponseMessage response = await admin.PutAsJsonAsync($"api/admin/users/{userId}/access-rules",
                new { rules = addresses.Select(a => new { type = "RECIPIENT_EMAIL", value = a }).ToArray() });
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new InvalidOperationException($"E2E: zapis reguł zwrócił {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            }
        }

        public static string GetXsrf(CookieContainer cookies, Uri baseUrl) =>
            cookies.GetCookies(baseUrl).Cast<System.Net.Cookie>().FirstOrDefault(c => c.Name == "XSRF-TOKEN")?.Value
            ?? cookies.GetAllCookies().Cast<System.Net.Cookie>().First(c => c.Name == "XSRF-TOKEN").Value;
    }
}
