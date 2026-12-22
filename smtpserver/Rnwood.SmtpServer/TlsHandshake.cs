// <copyright file="TlsHandshake.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.IO;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;

namespace Rnwood.SmtpServer;

/// <summary>Server side TLS handshake with a time limit (audit stage 11, S11-005).</summary>
internal static class TlsHandshake
{
    /// <summary>Default time limit; the same as the read timeout of one command.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Runs the handshake and fails with an <see cref="IOException" /> (a network error of the session) when it takes too long.</summary>
    internal static async Task<Stream> AuthenticateAsync(Stream stream, SslServerAuthenticationOptions options, ISmtpServer server)
    {
        SslStream sslStream = new SslStream(stream);
        using CancellationTokenSource timeout = new CancellationTokenSource((server as SmtpServer)?.TlsHandshakeTimeout ?? DefaultTimeout);
        try
        {
            await sslStream.AuthenticateAsServerAsync(options, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested)
        {
            throw new IOException("The TLS handshake timed out.", exception);
        }

        return sslStream;
    }
}
