using AwesomeAssertions;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.SSCertGenerator
{
    public class CertificateTests
    {
        [Fact]
        public void CanGenerateSelfSignedCertificate()
        {
            var cert = FakeSmtp.Server.SSCertGenerator.CreateSelfSignedCertificate("localhost");
            cert.Should().NotBeNull();
        }
    }
}