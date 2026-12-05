using System;
using System.Runtime.CompilerServices;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E
{
    public sealed class SkipInDockerFact : FactAttribute
    {
        public SkipInDockerFact([CallerFilePath] string sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (IsDockerMode())
            {
                Skip = "This test is not compatible with Docker execution due to custom port requirements.";
            }
        }

        private static bool IsDockerMode()
            => Environment.GetEnvironmentVariable("FAKESMTP_E2E_BINARY") == "docker";
    }
}