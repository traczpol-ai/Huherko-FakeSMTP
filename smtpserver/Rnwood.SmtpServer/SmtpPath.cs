// <copyright file="SmtpPath.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Rnwood.SmtpServer;

/// <summary>
///     Reads the argument of <c>MAIL FROM:</c> and <c>RCPT TO:</c> (RFC 5321, 4.1.1.2, 4.1.1.3 and 4.1.2): a colon, an address in
///     angle brackets, then optional parameters. The address is a plain <c>local-part@domain</c>: no display name, no nested
///     brackets, no spaces outside quotes.
///     <para>
///     More is accepted than the RFC grammar in these points, because real clients send it and the meaning is clear: spaces around
///     the colon, <c>_</c> in a domain name, letters outside ASCII without the SMTPUTF8 parameter, and parts longer than the limits.
///     </para>
/// </summary>
public static class SmtpPath
{
    private const string AtomSymbols = "!#$%&'*+-/=?^_`{|}~";

    /// <summary>
    ///     Splits a subcommand such as <c>FROM:&lt;a@example.com&gt; SIZE=10</c>.
    /// </summary>
    /// <param name="command">The subcommand, starting with <c>FROM</c> or <c>TO</c>.</param>
    /// <param name="address">The address without brackets and without a source route; empty for <c>&lt;&gt;</c>.</param>
    /// <param name="parameters">The parameters after the address.</param>
    /// <returns><c>false</c> when the colon, a bracket or the space before the parameters is missing.</returns>
    public static bool TryParse(SmtpCommand command, out string address, out string[] parameters)
    {
        address = null;
        parameters = Array.Empty<string>();

        string text = (command?.Text ?? string.Empty).Substring(command?.Verb?.Length ?? 0).TrimStart(' ');
        if (!text.StartsWith(":", StringComparison.Ordinal))
        {
            return false;
        }

        text = text.Substring(1).TrimStart(' ');
        if (!text.StartsWith("<", StringComparison.Ordinal))
        {
            return false;
        }

        int end = FindClosingBracket(text);
        if (end < 0)
        {
            return false;
        }

        string rest = text.Substring(end + 1);
        if (rest.Length > 0 && rest[0] != ' ')
        {
            return false;
        }

        address = RemoveSourceRoute(text.Substring(1, end - 1));
        parameters = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return true;
    }

    /// <summary>Whether the text is a <c>local-part@domain</c> address (RFC 5321, 4.1.2).</summary>
    /// <param name="address">The address without angle brackets.</param>
    /// <returns><c>true</c> for a valid address.</returns>
    public static bool IsMailbox(string address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return false;
        }

        int at = address[0] == '"' ? FindEndOfQuotedString(address) + 1 : address.IndexOf('@');
        if (at <= 0 || at >= address.Length || address[at] != '@')
        {
            return false;
        }

        return (address[0] == '"' || IsDotString(address.Substring(0, at))) && IsDomain(address.Substring(at + 1));
    }

    private static int FindClosingBracket(string text)
    {
        bool quoted = false;
        for (int i = 1; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted && c == '\\')
            {
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == '>' && !quoted)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>RFC 5321, 4.1.1.3 and appendix C: <c>@relay1,@relay2:user@domain</c> must be accepted and the route ignored.</summary>
    private static string RemoveSourceRoute(string path)
    {
        int colon = path.IndexOf(':');
        return path.StartsWith("@", StringComparison.Ordinal) && colon > 0 && colon < path.Length - 1
               && path.Substring(0, colon).Split(',').All(hop => hop.StartsWith("@", StringComparison.Ordinal) && IsDomain(hop.Substring(1)))
            ? path.Substring(colon + 1)
            : path;
    }

    /// <summary>Position of the closing quote, or -1. Quoted text holds printable characters; a backslash escapes the next one.</summary>
    private static int FindEndOfQuotedString(string text)
    {
        for (int i = 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                return i;
            }

            if (c == '\\' && ++i >= text.Length)
            {
                return -1;
            }

            if (char.IsControl(text[i]))
            {
                return -1;
            }
        }

        return -1;
    }

    private static bool IsDotString(string text) =>
        text.Split('.').All(atom => atom.Length > 0 && atom.All(IsAtomCharacter));

    private static bool IsAtomCharacter(char c) =>
        IsLetterOrDigit(c) || AtomSymbols.IndexOf(c) >= 0;

    private static bool IsLetterOrDigit(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
        || (c > 127 && !char.IsControl(c) && !char.IsWhiteSpace(c));

    private static bool IsDomain(string text)
    {
        if (text.StartsWith("[", StringComparison.Ordinal))
        {
            return text.EndsWith("]", StringComparison.Ordinal) && IsAddressLiteral(text.Substring(1, text.Length - 2));
        }

        return text.Split('.').All(label => label.Length > 0 && label[0] != '-' && label[label.Length - 1] != '-'
                                            && label.All(c => IsLetterOrDigit(c) || c == '-' || c == '_'));
    }

    private static bool IsAddressLiteral(string text)
    {
        const string v6 = "IPv6:";
        if (text.StartsWith(v6, StringComparison.OrdinalIgnoreCase))
        {
            string value = text.Substring(v6.Length);
            return value.IndexOfAny(new[] { '%', '[', ']', '/' }) < 0
                   && IPAddress.TryParse(value, out IPAddress ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;
        }

        return text.Split('.').Length == 4 && text.All(c => c == '.' || (c >= '0' && c <= '9'))
               && IPAddress.TryParse(text, out _);
    }
}
