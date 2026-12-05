// <copyright file="AuthenticationValidationInvocationTests.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System.Threading;
using System.Threading.Tasks;
using Rnwood.SmtpServer.Extensions.Auth;
using Xunit;

namespace Rnwood.SmtpServer.Tests;

/// <summary>
///     Fork Huherko FakeSMTP, O3 (ADR-040): każdy handler walidacji danych logowania jest wywoływany dokładnie raz na próbę
///     (wcześniej leniwe zapytanie LINQ wywoływało go dwa razy, co podwajało licznik nieudanych logowań).
/// </summary>
public class AuthenticationValidationInvocationTests
{
    [Theory]
    [InlineData(AuthenticationResult.Success)]
    [InlineData(AuthenticationResult.Failure)]
    public async Task ValidateAuthenticationCredentials_InvokesEachHandlerOnce(AuthenticationResult answer)
    {
        var options = (ServerOptions)ServerOptions.Builder().Build();
        int calls = 0;
        options.AuthenticationCredentialsValidationRequiredEventHandler += (_, e) =>
        {
            Interlocked.Increment(ref calls);
            e.AuthenticationResult = answer;
            return Task.CompletedTask;
        };

        var mocks = new TestMocks();
        AuthenticationResult result = await options.ValidateAuthenticationCredentials(mocks.Connection.Object,
            new PlainAuthenticationCredentials("user", "password"));

        Assert.Equal(answer, result);
        Assert.Equal(1, calls);
    }
}
