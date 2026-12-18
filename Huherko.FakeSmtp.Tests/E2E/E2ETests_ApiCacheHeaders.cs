using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Security;
using MimeKit;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// ADR-084 (upstream #2165) na prawdziwym procesie: żadna odpowiedź <c>/api</c> z treścią wiadomości ani listą
    /// nie może trafić do cache przeglądarki lub serwera pośredniczącego (wcześniej treść miała roczny cache klienta).
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_ApiCacheHeaders : E2ETests
    {
        public E2ETests_ApiCacheHeaders(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void ApiResponsesWithMailContent_AreNoStore()
        {
            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    using (var smtp = CreateSmtpClientWithLogging())
                    {
                        smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
                        smtp.CheckCertificateRevocation = false;
                        var message = new MimeMessage();
                        message.From.Add(MailboxAddress.Parse("sender@sender.example"));
                        message.To.Add(MailboxAddress.Parse("rcpt@example.com"));
                        message.Subject = "cache-check";
                        message.Body = new BodyBuilder { TextBody = "Body cache-check", HtmlBody = "<p>Body cache-check</p>" }.ToMessageBody(); // /html answers 404 for a message without an HTML part
                        smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
                        smtp.Send(message);
                        smtp.Disconnect(true);
                    }

                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    string id = null;
                    for (int i = 0; i < 50 && id == null; i++)
                    {
                        var list = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=50")).RootElement;
                        foreach (var item in list.GetProperty("results").EnumerateArray())
                        {
                            id = item.GetProperty("id").GetString();
                        }

                        if (id == null) await Task.Delay(200);
                    }

                    id.Should().NotBeNull();

                    foreach (string path in new[]
                    {
                        "api/messages?pageSize=50", $"api/messages/{id}", $"api/messages/{id}/html", $"api/messages/{id}/plaintext",
                        $"api/messages/{id}/raw", $"api/messages/{id}/source", $"api/messages/{id}/download",
                        $"api/messages/{id}/attachments",
                    })
                    {
                        using HttpResponseMessage response = await admin.GetAsync(path);
                        response.StatusCode.Should().Be(HttpStatusCode.OK, path);
                        response.Headers.CacheControl.Should().NotBeNull(path);
                        response.Headers.CacheControl.NoStore.Should().BeTrue(path);
                        response.Headers.CacheControl.MaxAge.Should().BeNull(path);
                        response.Headers.CacheControl.Public.Should().BeFalse(path);
                    }
                }).GetAwaiter().GetResult();
            });
        }
    }
}
