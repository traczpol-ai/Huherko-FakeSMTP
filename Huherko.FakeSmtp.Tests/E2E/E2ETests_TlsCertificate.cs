using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Tests.Server.Tls;
using MailKit.Security;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// ADR-047 na prawdziwym procesie: administrator wgrywa PFX przez api/admin/tls-certificate, serwer SMTP po restarcie
    /// przedstawia nowy certyfikat w STARTTLS, „Przywróć” wraca do samopodpisanego. User dostaje 403; hasło PFX nie trafia
    /// do odpowiedzi, audytu, logu serwera ani plików ustawień.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_TlsCertificate : E2ETests
    {
        internal const string PfxPassword = "E2E-Pfx-Haslo-Certyfikatu-9";
        private const string BobTemp = "Tymczasowe-Haslo-Tls-2026";

        public E2ETests_TlsCertificate(ITestOutputHelper output) : base(output)
        {
        }

        internal static MultipartFormDataContent Form(byte[] pfx, string password)
        {
            var file = new ByteArrayContent(pfx);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/x-pkcs12");
            return new MultipartFormDataContent
            {
                { file, "file", "server.pfx" },
                { new StringContent(password ?? ""), "password" },
            };
        }

        /// <summary>Odcisk certyfikatu, który serwer przedstawia po STARTTLS (null, gdy połączenie się nie udało).</summary>
        internal string SmtpCertificateThumbprint(int port)
        {
            using var smtp = CreateSmtpClientWithLogging();
            string thumbprint = null;
            smtp.CheckCertificateRevocation = false;
            smtp.ServerCertificateValidationCallback = (s, c, h, e) =>
            {
                thumbprint = c == null ? null : X509CertificateLoader.LoadCertificate(c.GetRawCertData()).Thumbprint;
                return true;
            };
            try
            {
                smtp.Connect("localhost", port, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
                smtp.Disconnect(true);
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or MailKit.ProtocolException or OperationCanceledException or SslHandshakeException)
            {
                return null;
            }

            return thumbprint;
        }

        /// <summary>
        /// Port domyślnego listenera SMTP. Przy --smtpport=0 restart serwera po zmianie ustawień otwiera nowy losowy port,
        /// więc test pyta o aktualny w api/admin/listeners.
        /// </summary>
        internal static async Task<int?> CurrentSmtpPort(HttpClient admin)
        {
            var listeners = JsonDocument.Parse(await admin.GetStringAsync("api/admin/listeners")).RootElement;
            foreach (var l in listeners.EnumerateArray())
            {
                if (l.GetProperty("protocol").GetString() == "SMTP" && l.GetProperty("isDefault").GetBoolean()
                    && l.GetProperty("status").GetString() == "Running")
                {
                    string endpoint = l.GetProperty("listeningEndpoints").EnumerateArray().Select(e => e.GetString()).FirstOrDefault();
                    if (endpoint != null && int.TryParse(endpoint[(endpoint.LastIndexOf(':') + 1)..], out int port) && port > 0)
                    {
                        return port;
                    }
                }
            }

            return null;
        }

        internal async Task<string> WaitForSmtpCertificate(HttpClient admin, string expected, bool equal = true)
        {
            string last = null;
            for (int i = 0; i < 100; i++)
            {
                int? port = await CurrentSmtpPort(admin);
                last = port == null ? null : SmtpCertificateThumbprint(port.Value);
                if (last != null && (last == expected) == equal)
                {
                    return last;
                }

                await Task.Delay(200);
            }

            return last;
        }

        [Fact]
        public void Administrator_ReplacesAndRestoresTlsCertificate_WithoutLeakingPassword()
        {
            string dataDir = Path.Combine(Path.GetTempPath(), "fakesmtp-e2e-tls-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "appsettings.json"), "{}");

            try
            {
                RunE2ETest(context =>
                {
                    Task.Run(async () =>
                    {
                        var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);

                        // Stan początkowy: samopodpisany certyfikat wygenerowany przy starcie (--tlsmode=StartTls).
                        var initial = JsonDocument.Parse(await admin.GetStringAsync("api/admin/tls-certificate")).RootElement;
                        initial.GetProperty("source").GetString().Should().Be("SelfSigned");
                        initial.GetProperty("canUpload").GetBoolean().Should().BeTrue();
                        string selfSigned = initial.GetProperty("certificate").GetProperty("thumbprint").GetString();
                        (await WaitForSmtpCertificate(admin, selfSigned)).Should().Be(selfSigned);

                        // Zwykły użytkownik nie ma dostępu.
                        (await admin.PostAsJsonAsync("api/admin/users", new { userName = "tlsbob", role = "User", password = BobTemp, confirmPassword = BobTemp }))
                            .StatusCode.Should().Be(HttpStatusCode.Created);
                        var cookies = new CookieContainer();
                        var bob = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false }) { BaseAddress = E2EAuthHelper.Combine(context.BaseUrl, "") };
                        await E2EAuthHelper.LoginAsync(bob, cookies, context.BaseUrl, "tlsbob", BobTemp);
                        (await bob.GetAsync("api/admin/tls-certificate")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
                        (await bob.DeleteAsync("api/admin/tls-certificate")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                        using var cert = TlsTestCertificates.Rsa("localhost");
                        byte[] pfx = TlsTestCertificates.Pfx(cert, PfxPassword);
                        (await bob.PostAsync("api/admin/tls-certificate", Form(pfx, PfxPassword))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

                        // Sprawdzenie: złe hasło = 400, dobre = 200 bez zmiany.
                        (await admin.PostAsync("api/admin/tls-certificate/validate", Form(pfx, "zle-haslo"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
                        var validated = await admin.PostAsync("api/admin/tls-certificate/validate", Form(pfx, PfxPassword));
                        validated.StatusCode.Should().Be(HttpStatusCode.OK, await validated.Content.ReadAsStringAsync());
                        Directory.Exists(Path.Combine(dataDir, "tls")).Should().BeFalse();

                        // Wgranie: odpowiedź z danymi certyfikatu, serwer SMTP przedstawia nowy certyfikat.
                        var uploaded = await admin.PostAsync("api/admin/tls-certificate", Form(pfx, PfxPassword));
                        string uploadedBody = await uploaded.Content.ReadAsStringAsync();
                        uploaded.StatusCode.Should().Be(HttpStatusCode.OK, uploadedBody);
                        uploadedBody.Should().Contain(cert.Thumbprint).And.NotContain(PfxPassword);
                        (await WaitForSmtpCertificate(admin, cert.Thumbprint)).Should().Be(cert.Thumbprint);

                        var status = JsonDocument.Parse(await admin.GetStringAsync("api/admin/tls-certificate")).RootElement;
                        status.GetProperty("source").GetString().Should().Be("Uploaded");
                        status.GetProperty("certificate").GetProperty("thumbprint").GetString().Should().Be(cert.Thumbprint);
                        status.GetProperty("certificate").GetProperty("matchesHostName").GetBoolean().Should().BeTrue();

                        // Hasło nigdzie nie zostało zapisane.
                        File.ReadAllText(Path.Combine(dataDir, "appsettings.json")).Should().Contain("TlsManagedCertificate").And.NotContain(PfxPassword);
                        Directory.GetFiles(Path.Combine(dataDir, "tls")).Should().ContainSingle();
                        string audit = await admin.GetStringAsync("api/admin/audit?pageSize=200");
                        audit.Should().Contain("settings.tls_certificate.replaced").And.Contain(cert.Thumbprint).And.NotContain(PfxPassword).And.NotContain("zle-haslo");
                        string serverLog = await admin.GetStringAsync("api/serverlog");
                        serverLog.Should().Contain(cert.Thumbprint).And.NotContain(PfxPassword);

                        // Przywrócenie: z powrotem samopodpisany.
                        var restored = await admin.DeleteAsync("api/admin/tls-certificate");
                        restored.StatusCode.Should().Be(HttpStatusCode.OK);
                        JsonDocument.Parse(await restored.Content.ReadAsStringAsync()).RootElement.GetProperty("source").GetString().Should().Be("SelfSigned");
                        (await WaitForSmtpCertificate(admin, cert.Thumbprint, equal: false)).Should().NotBeNull().And.NotBe(cert.Thumbprint);
                        Directory.GetFiles(Path.Combine(dataDir, "tls")).Should().BeEmpty();
                        (await admin.GetStringAsync("api/admin/audit?pageSize=200")).Should().Contain("settings.tls_certificate.restored");
                    }).GetAwaiter().GetResult();
                }, new E2ETestOptions { UserSettingsDir = dataDir });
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

        [Fact]
        public void LockedSettings_UploadIsRejected()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    var status = JsonDocument.Parse(await admin.GetStringAsync("api/admin/tls-certificate")).RootElement;
                    status.GetProperty("canUpload").GetBoolean().Should().BeFalse();

                    using var cert = TlsTestCertificates.Rsa("localhost");
                    var response = await admin.PostAsync("api/admin/tls-certificate", Form(TlsTestCertificates.Pfx(cert, PfxPassword), PfxPassword));
                    response.StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await admin.DeleteAsync("api/admin/tls-certificate")).StatusCode.Should().Be(HttpStatusCode.Conflict);
                }).GetAwaiter().GetResult();
            });
        }
    }
}
