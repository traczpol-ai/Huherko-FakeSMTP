// <copyright file="SmtpPathTests.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using Xunit;

namespace Rnwood.SmtpServer.Tests;

/// <summary>The form of the MAIL FROM and RCPT TO argument (RFC 5321, 4.1.2).</summary>
public class SmtpPathTests
{
    [Theory]
    [InlineData("FROM:<a@example.com>", "a@example.com")]
    [InlineData("from: <a@example.com>", "a@example.com")]
    [InlineData("FROM : <a@example.com> ", "a@example.com")]
    [InlineData("FROM:<>", "")]
    [InlineData("FROM:<\"a>b\"@example.com>", "\"a>b\"@example.com")]
    [InlineData("FROM:<\"a\\\">b\"@example.com>", "\"a\\\">b\"@example.com")]
    [InlineData("TO:<@one.example,@two.example:a@example.com>", "a@example.com")]
    public void Path_IsRead(string text, string expected)
    {
        Assert.True(SmtpPath.TryParse(new SmtpCommand(text), out string address, out string[] parameters));
        Assert.Equal(expected, address);
        Assert.Empty(parameters);
    }

    [Fact]
    public void Parameters_AreSplitOnSpaces()
    {
        Assert.True(SmtpPath.TryParse(new SmtpCommand("FROM:<a@example.com>  SIZE=10  AUTH=<>"), out _, out string[] parameters));
        Assert.Equal(new[] { "SIZE=10", "AUTH=<>" }, parameters);
    }

    [Theory]
    [InlineData("FROM")]
    [InlineData("FROM:")]
    [InlineData("FROM <a@example.com>")]
    [InlineData("FROM::<a@example.com>")]
    [InlineData("FROM:a@example.com")]
    [InlineData("FROM:<a@example.com")]
    [InlineData("FROM:a@example.com>")]
    [InlineData("FROM:<")]
    [InlineData("FROM:<\"a@example.com>")]
    [InlineData("FROM:<a@example.com>SIZE=10")]
    [InlineData("FROM:Name <a@example.com>")]
    [InlineData("")]
    public void BrokenPath_IsRefused(string text) =>
        Assert.False(SmtpPath.TryParse(new SmtpCommand(text), out _, out _));

    [Theory]
    [InlineData("a@b")]
    [InlineData("first.last+tag@mail.example.com")]
    [InlineData("!#$%&'*+-/=?^_`{|}~@example.com")]
    [InlineData("a@my_host.example")]
    [InlineData("a@xn--bcher-kva.example")]
    [InlineData("a@bücher.example")]
    [InlineData("zażółć@example.com")]
    [InlineData("\"a b\"@example.com")]
    [InlineData("\"a@b\"@example.com")]
    [InlineData("a@[192.0.2.1]")]
    [InlineData("a@[IPv6:2001:db8::1]")]
    public void ValidMailbox(string address) => Assert.True(SmtpPath.IsMailbox(address));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("@example.com")]
    [InlineData("a@")]
    [InlineData("a@b@example.com")]
    [InlineData("a b@example.com")]
    [InlineData(" a@example.com")]
    [InlineData("a@example.com ")]
    [InlineData("a@exa mple.com")]
    [InlineData(".a@example.com")]
    [InlineData("a.@example.com")]
    [InlineData("a..b@example.com")]
    [InlineData("a@example..com")]
    [InlineData("a@.example.com")]
    [InlineData("a@example.com.")]
    [InlineData("a@-example.com")]
    [InlineData("a@example-.com")]
    [InlineData("a@example.com,b@example.com")]
    [InlineData("a@example.com;b@example.com")]
    [InlineData("mailto:a@example.com")]
    [InlineData("<a@example.com>")]
    [InlineData("Name <a@example.com>")]
    [InlineData("a\t@example.com")]
    [InlineData("a\u0085@example.com")]
    [InlineData("a\u00a0b@example.com")]
    [InlineData("\"a@example.com")]
    [InlineData("\"a\"b@example.com")]
    [InlineData("\"a\\\"@example.com")]
    [InlineData("\"")]
    [InlineData("a@[192.0.2]")]
    [InlineData("a@[192.0.2.256]")]
    [InlineData("a@[192.0.2.1")]
    [InlineData("a@[2001:db8::1]")]
    [InlineData("a@[IPv6:192.0.2.1]")]
    [InlineData("a@[]")]
    public void InvalidMailbox(string address) => Assert.False(SmtpPath.IsMailbox(address));
}
