// <copyright file="EhloVerb.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System.Threading.Tasks;
using Rnwood.SmtpServer.Extensions;

namespace Rnwood.SmtpServer.Verbs;

/// <summary>
///     Defines the <see cref="EhloVerb" />.
/// </summary>
public class EhloVerb : IVerb
{
    /// <inheritdoc />
    public async Task Process(IConnection connection, SmtpCommand command)
    {
        // S11-027 (RFC 5321, 4.1.4): a new greeting ends a started message, as RSET does.
        await connection.AbortMessage().ConfigureAwait(false);
        connection.Session.ClientName = command.ArgumentsText ?? string.Empty;

        SmtpStringBuilder text = new SmtpStringBuilder();
        text.AppendLine("Nice to meet you.");

        foreach (IExtensionProcessor extensionProcessor in connection.ExtensionProcessors)
        {
            foreach (string ehloKeyword in await extensionProcessor.GetEHLOKeywords().ConfigureAwait(false))
            {
                text.AppendLine(ehloKeyword);
            }
        }

        await connection.WriteResponse(new SmtpResponse(StandardSmtpResponseCode.OK, text.ToString().TrimEnd()))
            .ConfigureAwait(false);
    }
}
