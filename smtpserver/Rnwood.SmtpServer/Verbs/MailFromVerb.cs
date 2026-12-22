// <copyright file="MailFromVerb.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System.Threading.Tasks;

namespace Rnwood.SmtpServer.Verbs;

/// <summary>
///     Defines the <see cref="MailFromVerb" />.
/// </summary>
public class MailFromVerb : IVerb
{
    /// <summary>
    ///     Defines the currentDateTimeProvider.
    /// </summary>
    private readonly ICurrentDateTimeProvider currentDateTimeProvider;

    /// <summary>
    ///     Initializes a new instance of the <see cref="MailFromVerb" /> class.
    /// </summary>
    public MailFromVerb()
        : this(new CurrentDateTimeProvider())
    {
    }

    /// <summary>
    ///     Initializes a new instance of the <see cref="MailFromVerb" /> class.
    /// </summary>
    /// <param name="currentDateTimeProvider">The currentDateTimeProvider<see cref="ICurrentDateTimeProvider" />.</param>
    public MailFromVerb(ICurrentDateTimeProvider currentDateTimeProvider)
    {
        ParameterProcessorMap = new ParameterProcessorMap();
        this.currentDateTimeProvider = currentDateTimeProvider;
    }

    /// <summary>
    ///     Gets the ParameterProcessorMap.
    /// </summary>
    public ParameterProcessorMap ParameterProcessorMap { get; }

    /// <inheritdoc />
    public async Task Process(IConnection connection, SmtpCommand command)
    {
        // RFC 5321, 4.1.1.1 and 4.1.4: a transaction needs EHLO or HELO first (again after STARTTLS, RFC 3207, 4.2).
        if (connection.Session.ClientName == null)
        {
            await connection.WriteResponse(new SmtpResponse(
                StandardSmtpResponseCode.BadSequenceOfCommands,
                "Send EHLO or HELO first")).ConfigureAwait(false);
            return;
        }

        if (connection.CurrentMessage != null)
        {
            await connection.WriteResponse(new SmtpResponse(
                StandardSmtpResponseCode.BadSequenceOfCommands,
                "You already told me who the message was from")).ConfigureAwait(false);
            return;
        }

        // RFC 5321, 3.3 and 4.1.1.2: "MAIL FROM:", an address in angle brackets (or <> for a bounce), then parameters.
        if (!SmtpPath.TryParse(command, out string from, out string[] parameters))
        {
            await connection.WriteResponse(
                new SmtpResponse(
                    StandardSmtpResponseCode.SyntaxErrorInCommandArguments,
                    "Must specify from address as MAIL FROM:<address> or MAIL FROM:<>")).ConfigureAwait(false);
            return;
        }

        if (from.Length > 0 && !SmtpPath.IsMailbox(from))
        {
            await connection.WriteResponse(
                new SmtpResponse(
                    StandardSmtpResponseCode.SyntaxErrorInCommandArguments,
                    "The from address must have the form user@domain")).ConfigureAwait(false);
            return;
        }

        await connection.Server.Options.OnMessageStart(connection, from).ConfigureAwait(false);
        await connection.NewMessage().ConfigureAwait(false);
        connection.CurrentMessage.ReceivedDate = currentDateTimeProvider.GetCurrentDateTime();
        connection.CurrentMessage.From = from;

        try
        {
            await ParameterProcessorMap.Process(connection, parameters, true).ConfigureAwait(false);
            await connection.WriteResponse(new SmtpResponse(StandardSmtpResponseCode.OK, "New message started"))
                .ConfigureAwait(false);
        }
        catch
        {
            await connection.AbortMessage().ConfigureAwait(false);
            throw;
        }
    }
}
