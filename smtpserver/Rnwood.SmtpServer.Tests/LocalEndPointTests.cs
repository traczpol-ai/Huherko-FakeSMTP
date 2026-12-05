// <copyright file="LocalEndPointTests.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using MimeKit;
using Moq;
using Xunit;

namespace Rnwood.SmtpServer.Tests;

/// <summary>
///     Tests that the local endpoint (listener address and port) the client connected to is exposed on the session.
/// </summary>
public class LocalEndPointTests
{
    [Fact]
    public async Task TcpClientConnectionChannel_ExposesLocalEndPointOfAcceptedConnection()
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();

            using TcpClient client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);

            using TcpClient serverTcpClient = await acceptTask;
            TcpClientConnectionChannel channel = new TcpClientConnectionChannel(serverTcpClient, Encoding.Default);

            Assert.NotNull(channel.LocalEndPoint);
            Assert.Equal(port, channel.LocalEndPoint.Port);
            Assert.Equal(IPAddress.Loopback, channel.LocalEndPoint.Address);
            Assert.Equal(IPAddress.Loopback, channel.ClientIPAddress);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ServerOptions_OnCreateNewSession_CopiesLocalEndPointFromChannel()
    {
        var localEndPoint = new IPEndPoint(IPAddress.Parse("10.1.2.3"), 2525);
        var channel = new Mock<IConnectionChannel>();
        channel.SetupGet(c => c.ClientIPAddress).Returns(IPAddress.Parse("192.0.2.10"));
        channel.SetupGet(c => c.LocalEndPoint).Returns(localEndPoint);

        var options = new ServerOptions(false, false, "test", (int)StandardSmtpPort.AssignAutomatically, false,
            Array.Empty<string>(), Array.Empty<string>(), null, null, SslProtocols.None, null, null);

        IEditableSession session = await options.OnCreateNewSession(channel.Object);

        Assert.Equal(localEndPoint, session.LocalEndPoint);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), session.ClientAddress);
    }

    [Fact]
    public void Session_LocalEndPoint_DefaultsToNull()
    {
        ISession session = new MemorySession(IPAddress.Loopback, DateTime.Now);

        Assert.Null(session.LocalEndPoint);
    }

    [Fact]
    public async Task ReceivedMessage_Session_HasListenerPortAndClientAddress()
    {
        using SmtpServer server = new SmtpServer(new ServerOptions(false, false, "test",
            (int)StandardSmtpPort.AssignAutomatically, false, [], [], null, null, SslProtocols.None, null, null));
        ConcurrentBag<IMessage> messages = new ConcurrentBag<IMessage>();
        server.MessageReceivedEventHandler += (o, ea) =>
        {
            messages.Add(ea.Message);
            return Task.CompletedTask;
        };
        server.Start();
        int port = server.ListeningEndpoints.First().Port;

        using (SmtpClient client = new SmtpClient())
        {
            await client.ConnectAsync("127.0.0.1", port, MailKit.Security.SecureSocketOptions.None);
            MimeMessage message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse("from@example.com"));
            message.To.Add(MailboxAddress.Parse("to@example.com"));
            message.Subject = "Test";
            message.Body = new TextPart("plain") { Text = "Body" };
            await client.SendAsync(new MailKit.SendRequest(message));
            await client.DisconnectAsync(true);
        }

        IMessage received = Assert.Single(messages);
        Assert.NotNull(received.Session.LocalEndPoint);
        Assert.Equal(port, received.Session.LocalEndPoint.Port);
        Assert.True(IPAddress.IsLoopback(received.Session.ClientAddress));
    }
}
