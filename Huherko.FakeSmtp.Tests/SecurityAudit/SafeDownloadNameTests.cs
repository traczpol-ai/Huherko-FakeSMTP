using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Html;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>Security audit 2026-12 (SA-007): attachment names from the sender cannot carry paths or illegal characters.</summary>
    public class SafeDownloadNameTests
    {
        [Theory]
        [InlineData("../../etc/passwd", "passwd")]
        [InlineData("..\\..\\Windows\\evil.exe", "evil.exe")]
        [InlineData("C:\\temp\\a.txt", "a.txt")]
        [InlineData("report.pdf", "report.pdf")]
        [InlineData("na\"me<>|*?.txt", "na_me_____.txt")]
        [InlineData("line\r\nbreak.txt", "line__break.txt")]
        [InlineData("..", "fallback.bin")]
        [InlineData("...  ", "fallback.bin")]
        [InlineData("   ", "fallback.bin")]
        [InlineData(null, "fallback.bin")]
        [InlineData("dir/", "fallback.bin")]
        public void RemovesPathsAndIllegalCharacters(string input, string expected)
        {
            ContentSecurityHeaders.SafeDownloadName(input, "fallback.bin").Should().Be(expected);
        }

        [Fact]
        public void VeryLongNamesAreShortened()
        {
            ContentSecurityHeaders.SafeDownloadName(new string('a', 1000) + ".txt", "f").Length.Should().BeLessThanOrEqualTo(200);
        }
    }
}
