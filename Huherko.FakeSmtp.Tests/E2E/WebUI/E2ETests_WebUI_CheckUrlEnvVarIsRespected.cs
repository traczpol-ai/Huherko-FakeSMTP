using System;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    [Collection("E2ETests")]
    public class E2ETests_WebUI_CheckUrlEnvVarIsRespected : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_CheckUrlEnvVarIsRespected(ITestOutputHelper output) : base(output)
        {
        }

        [SkipInDockerFact]
        public void CheckUrlEnvVarIsRespected()
        {
            // Etap 3c: test nie używa UI, a serwer słucha na 127.0.0.2, więc bez logowania.
            UITestOptions options = new UITestOptions { SkipLogin = true };
            options.EnvironmentVariables["SERVEROPTIONS__URLS"] = "http://127.0.0.2:2345;";

            RunUITestAsync($"{nameof(CheckUrlEnvVarIsRespected)}", (page, baseUrl, smtpPortNumber) =>
            {
                Assert.Equal(2345, baseUrl.Port);
                return Task.CompletedTask;
            }, options);
        }
    }
}