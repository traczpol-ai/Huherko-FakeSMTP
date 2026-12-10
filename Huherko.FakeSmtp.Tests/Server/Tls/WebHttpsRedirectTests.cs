using Huherko.FakeSmtp.Server.Tls;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Tls
{
    /// <summary>ADR-052: cel przekierowania HTTP -> HTTPS panelu.</summary>
    public class WebHttpsRedirectTests
    {
        [Theory]
        [InlineData("https://*:5443", 5443)]
        [InlineData("https://+:8443/", 8443)]
        [InlineData("https://[::]:9443", 9443)]
        [InlineData("https://example.test", 443)]
        public void FindHttpsPort_FindsPort(string address, int expected)
        {
            Assert.Equal(expected, WebHttpsRedirect.FindHttpsPort(new[] { "http://127.0.0.1:5000", address }));
        }

        [Fact]
        public void FindHttpsPort_NoHttpsAddress_ReturnsNull()
        {
            Assert.Null(WebHttpsRedirect.FindHttpsPort(new[] { "http://*:5000" }));
            Assert.Null(WebHttpsRedirect.FindHttpsPort(null));
        }

        [Fact]
        public void BuildTarget_KeepsHostPathAndQueryAndChangesPort()
        {
            string target = WebHttpsRedirect.BuildTarget("http", new HostString("mail.example.test", 5000), new PathString("/fakesmtp"),
                new PathString("/messages"), new QueryString("?a=1"), new[] { "http://*:5000", "https://*:5443" });

            Assert.Equal("https://mail.example.test:5443/fakesmtp/messages?a=1", target);
        }

        [Fact]
        public void BuildTarget_Port443_OmitsPort()
        {
            string target = WebHttpsRedirect.BuildTarget("http", new HostString("mail.example.test", 80), PathString.Empty, new PathString("/"),
                QueryString.Empty, new[] { "https://*:443" });

            Assert.Equal("https://mail.example.test/", target);
        }

        [Fact]
        public void BuildTarget_AlreadyHttpsOrNoHttpsAddress_ReturnsNull()
        {
            Assert.Null(WebHttpsRedirect.BuildTarget("https", new HostString("x", 5443), PathString.Empty, PathString.Empty, QueryString.Empty, new[] { "https://*:5443" }));
            Assert.Null(WebHttpsRedirect.BuildTarget("http", new HostString("x", 5000), PathString.Empty, PathString.Empty, QueryString.Empty, new[] { "http://*:5000" }));
        }
    }
}
