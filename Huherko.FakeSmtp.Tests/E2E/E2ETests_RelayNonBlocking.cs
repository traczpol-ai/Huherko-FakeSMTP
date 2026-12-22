using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit.Security;
using MimeKit;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    /// <summary>
    /// Regression: a relay rule whose target server hangs (accepts the connection, never sends the SMTP banner)
    /// or is the server's own SMTP listener must never delay the 250 reply or block reception of later mail.
    /// </summary>
    [Collection("E2ETests")]
    public class E2ETests_RelayNonBlocking : E2ETests
    {
        public E2ETests_RelayNonBlocking(ITestOutputHelper output) : base(output)
        {
        }

        private static TimeSpan SendSmtp(E2ETestContext context, string subject, string from, string to)
        {
            using var smtp = new MailKit.Net.Smtp.SmtpClient();
            smtp.ServerCertificateValidationCallback = (s, c, h, e) => true;
            smtp.CheckCertificateRevocation = false;
            smtp.Timeout = 15_000; // far below the relay timeout: a blocked reply fails the test
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(from));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            message.Body = new TextPart("plain") { Text = "Body " + subject };
            var sw = Stopwatch.StartNew();
            smtp.Connect("localhost", context.SmtpPortNumber, SecureSocketOptions.StartTls, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            smtp.Send(new MailKit.SendRequest(message));
            smtp.Disconnect(true);
            return sw.Elapsed;
        }

        private static async Task<JsonElement> WaitForMessage(HttpClient admin, string subject)
        {
            for (int i = 0; i < 100; i++)
            {
                var results = JsonDocument.Parse(await admin.GetStringAsync("api/messages?pageSize=100")).RootElement.GetProperty("results");
                var found = results.EnumerateArray().FirstOrDefault(r => r.GetProperty("subject").GetString() == subject);
                if (found.ValueKind != JsonValueKind.Undefined)
                {
                    return found.Clone();
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("Message not received: " + subject);
        }

        private static object Rule(string name, string recipientDomain, int port) => new
        {
            name,
            action = "FORWARD",
            scope = "AUTOMATIC",
            targetHost = "127.0.0.1",
            targetPort = port,
            targetTlsMode = "None",
            conditions = new[] { new { type = "RECIPIENT_DOMAIN", value = recipientDomain } },
        };

        [Fact]
        public void RelayToHangingOrOwnServer_DoesNotBlockReceivingMail()
        {
            using var hanging = new TcpListener(IPAddress.Loopback, 0);
            hanging.Start();
            int hangingPort = ((IPEndPoint)hanging.LocalEndpoint).Port;
            // Accept connections and keep them open without ever sending the SMTP banner.
            var held = new System.Collections.Concurrent.ConcurrentBag<TcpClient>();
            _ = Task.Run(async () =>
            {
                try { while (true) { held.Add(await hanging.AcceptTcpClientAsync()); } } catch { }
            });

            var options = new E2ETestOptions();
            options.EnvironmentVariables["RelayOptions__Enabled"] = "true";

            RunE2ETest(context =>
            {
                Task.Run(async () =>
                {
                    var (admin, _) = await E2EAuthHelper.CreateAuthenticatedHttpClientAsync(context.BaseUrl);
                    int laterListener;
                    using (var probe = new TcpListener(IPAddress.Loopback, 0))
                    {
                        probe.Start();
                        laterListener = ((IPEndPoint)probe.LocalEndpoint).Port;
                    }

                    var current = JsonDocument.Parse(await admin.GetStringAsync("api/admin/relay-rules")).RootElement;
                    // S11-031: a rule that points to a listener of this server is refused when it is saved.
                    var refused = await admin.PutAsJsonAsync("api/admin/relay-rules", new { rules = new[] { Rule("own listener", "loop.test", context.SmtpPortNumber) } });
                    refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                    (await refused.Content.ReadAsStringAsync()).Should().Contain("rules[0].targetHost").And.Contain("own SMTP listener");

                    var saved = await admin.PutAsJsonAsync("api/admin/relay-rules", new
                    {
                        expectedVersion = current.GetProperty("version").GetString(),
                        rules = new[]
                        {
                            Rule("hanging target", "hang.test", hangingPort),
                            Rule("own listener", "loop.test", laterListener),
                        },
                    });
                    (await saved.Content.ReadAsStringAsync()).Should().NotBeNull();
                    saved.StatusCode.Should().Be(HttpStatusCode.OK);

                    // The port becomes a listener of this server only after the rule was saved, so the check before sending has to find it.
                    var added = await admin.PostAsJsonAsync("api/admin/listeners",
                        new { name = "later", protocol = "SMTP", bindAddress = "127.0.0.1", port = laterListener, enabled = true, tlsMode = "None" });
                    added.IsSuccessStatusCode.Should().BeTrue(await added.Content.ReadAsStringAsync());

                    // Several messages for the hanging target, then a plain one: every reply must be quick.
                    for (int i = 0; i < 3; i++)
                    {
                        SendSmtp(context, "hang-" + i, "x@lab.test", "a@hang.test").Should().BeLessThan(TimeSpan.FromSeconds(10));
                    }

                    SendSmtp(context, "loop", "x@lab.test", "b@loop.test").Should().BeLessThan(TimeSpan.FromSeconds(10));
                    SendSmtp(context, "plain", "x@lab.test", "c@plain.test").Should().BeLessThan(TimeSpan.FromSeconds(10));

                    foreach (string subject in new[] { "hang-0", "hang-1", "hang-2", "loop", "plain" })
                    {
                        await WaitForMessage(admin, subject);
                    }

                    // The relay to its own listener is rejected with a clear error stored on the message.
                    string loopError = "";
                    for (int i = 0; i < 100 && !loopError.Contains("own SMTP listener"); i++)
                    {
                        var m = await WaitForMessage(admin, "loop");
                        var detail = JsonDocument.Parse(await admin.GetStringAsync("api/messages/" + m.GetProperty("id").GetGuid())).RootElement;
                        loopError = detail.TryGetProperty("relayError", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "";
                        if (!loopError.Contains("own SMTP listener")) await Task.Delay(100);
                    }

                    loopError.Should().Contain("own SMTP listener");
                    hanging.Stop();
                }).Wait();
            }, options);
        }
    }
}
