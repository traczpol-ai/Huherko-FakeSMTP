// <copyright file="ServerResilienceTests.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Rnwood.SmtpServer.Tests;

/// <summary>Audit stage 11 (S11-005, S11-006, S11-007): one bad client must not take the listener or a connection slot with it.</summary>
public class ServerResilienceTests
{
    private sealed class FailingOnceOptions : ServerOptions
    {
        private int calls;

        public FailingOnceOptions()
            : base(false, false, "test", 0, false, Array.Empty<string>(), Array.Empty<string>(), null, null, SslProtocols.None, null, null, null)
        {
        }

        public override Task<TimeSpan> GetReceiveTimeout(IConnectionChannel connectionChannel) =>
            System.Threading.Interlocked.Increment(ref calls) == 1
                ? throw new InvalidOperationException("simulated failure while a connection is set up")
                : base.GetReceiveTimeout(connectionChannel);
    }

    private static X509Certificate2 Certificate()
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx), null);
    }

    private static async Task<TcpClient> Connect(SmtpServer server)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.ListeningEndpoints[0].Port);
        return client;
    }

    private static async Task<string> ReadLine(StreamReader reader, int seconds = 10) =>
        await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(seconds));

    /// <summary>S11-006: the accept loop used to end for good after one exception, while IsRunning stayed true.</summary>
    [Fact]
    public async Task FailureWhileAcceptingOneClient_DoesNotStopTheListener()
    {
        using var server = new SmtpServer(new FailingOnceOptions());
        server.Start();

        using (TcpClient first = await Connect(server))
        {
            // The failed connection is closed, not left hanging.
            int read = await first.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, read);
        }

        using TcpClient second = await Connect(server);
        using var reader = new StreamReader(second.GetStream(), Encoding.ASCII);
        Assert.StartsWith("220", await ReadLine(reader));
        server.Stop();
    }

    /// <summary>Clients that reset the connection immediately (port scanners, health checks) leave the server usable.</summary>
    [Fact]
    public async Task ImmediateResets_LeaveTheListenerUsable()
    {
        using var server = new SmtpServer(new ServerOptions(false, false, "test", 0, false, Array.Empty<string>(), Array.Empty<string>(), null, null, SslProtocols.None, null, null, null));
        server.Start();
        for (int i = 0; i < 200; i++)
        {
            using TcpClient client = await Connect(server);
            client.LingerState = new LingerOption(true, 0);
        }

        using TcpClient last = await Connect(server);
        using var reader = new StreamReader(last.GetStream(), Encoding.ASCII);
        Assert.StartsWith("220", await ReadLine(reader));
        server.Stop();
    }

    /// <summary>S11-005: a client that never answers the TLS handshake used to hold its connection slot forever.</summary>
    [Fact]
    public async Task SilentClient_DuringImplicitTlsHandshake_IsDisconnected()
    {
        using X509Certificate2 certificate = Certificate();
        using var server = new SmtpServer(new ServerOptions(false, false, "test", 0, false, Array.Empty<string>(), Array.Empty<string>(), certificate, null, SslProtocols.None, null, null, null)) { TlsHandshakeTimeout = TimeSpan.FromSeconds(1) };
        server.Start();

        using TcpClient silent = await Connect(server);
        int read = await silent.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, read);
        server.Stop();
    }

    /// <summary>S11-005: the same for STARTTLS.</summary>
    [Fact]
    public async Task SilentClient_AfterStartTls_IsDisconnected()
    {
        using X509Certificate2 certificate = Certificate();
        using var server = new SmtpServer(new ServerOptions(false, false, "test", 0, false, Array.Empty<string>(), Array.Empty<string>(), null, certificate, SslProtocols.None, null, null, null)) { TlsHandshakeTimeout = TimeSpan.FromSeconds(1) };
        server.Start();

        using TcpClient client = await Connect(server);
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII, false, 1, true);
        await ReadLine(reader);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("STARTTLS\r\n"));
        Assert.StartsWith("220", await ReadLine(reader));

        int read = await client.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, read);
        server.Stop();
    }

    /// <summary>S11-007: client text that is echoed in a reply is data, not a format string.</summary>
    [Theory]
    [InlineData("MAIL {9}:x")]
    [InlineData("MAIL {:x")]
    [InlineData("MAIL }{0}:x")]
    [InlineData("RCPT {0:x}:y")]
    [InlineData("MAIL FROM:<a@example.com> {5}=1")]
    [InlineData("EHLO {0} {")]
    [InlineData("{0} {")]
    public async Task BracesInACommand_GetAReply_AndTheSessionGoesOn(string command)
    {
        using var server = new SmtpServer(new ServerOptions(false, false, "test", 0, false, Array.Empty<string>(), Array.Empty<string>(), null, null, SslProtocols.None, null, null, null));
        server.Start();
        using TcpClient client = await Connect(server);
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
        await ReadLine(reader);

        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(command + "\r\nNOOP\r\nQUIT\r\n"));

        string all = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Matches("(?s)^[25][0-9][0-9].*\n221 ", all);
        server.Stop();
    }

    /// <summary>A reply built from one string (for example by a validation expression) keeps its braces.</summary>
    [Fact]
    public void ResponseWithoutArguments_KeepsBraces() =>
        Assert.Equal("550 rejected {x} {0}\r\n", new SmtpResponse(550, "rejected {x} {0}").ToString());

    /// <summary>Positive control for the change above: placeholders still work when arguments are given.</summary>
    [Fact]
    public void ResponseWithArguments_IsFormatted() =>
        Assert.Equal("550 rejected a@example.com\r\n", new SmtpResponse(550, "rejected {0}", "a@example.com").ToString());
}
