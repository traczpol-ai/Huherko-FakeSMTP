// <copyright file="RcptToVerb.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.Threading.Tasks;

namespace Rnwood.SmtpServer.Verbs;

/// <summary>
///     Defines the <see cref="RcptToVerb" />.
/// </summary>
public class RcptToVerb : IVerb
{
    /// <inheritdoc />
    public async Task Process(IConnection connection, SmtpCommand command)
    {
        if (connection.CurrentMessage == null)
        {
            await connection.WriteResponse(new SmtpResponse(
                StandardSmtpResponseCode.BadSequenceOfCommands,
                "No current message")).ConfigureAwait(false);
            return;
        }

        // RFC 5321, 4.1.1.3: "RCPT TO:" and an address in angle brackets. No parameters are supported. <postmaster> needs no domain.
        if (!SmtpPath.TryParse(command, out string address, out string[] parameters) || parameters.Length > 0 ||
            !(SmtpPath.IsMailbox(address) || string.Equals(address, "postmaster", StringComparison.OrdinalIgnoreCase)))
        {
            await connection.WriteResponse(
                new SmtpResponse(
                    StandardSmtpResponseCode.SyntaxErrorInCommandArguments,
                    "Must specify to address as RCPT TO:<user@domain>")).ConfigureAwait(false);
            return;
        }

        await connection.Server.Options.OnMessageRecipientAdding(connection, connection.CurrentMessage, address)
            .ConfigureAwait(false);
        connection.CurrentMessage.Recipients.Add(address);
        await connection.WriteResponse(new SmtpResponse(StandardSmtpResponseCode.OK, "Recipient accepted"))
            .ConfigureAwait(false);
    }
}
