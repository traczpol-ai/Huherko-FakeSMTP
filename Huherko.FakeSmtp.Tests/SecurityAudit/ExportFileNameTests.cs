using Huherko.FakeSmtp.Server.Transfer;
using AwesomeAssertions;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityAudit
{
    /// <summary>SA-012: archive entry names built from a subject carry no characters that are special on Windows or in paths.</summary>
    public class ExportFileNameTests
    {
        [Theory]
        [InlineData("=HYPERLINK(\"http://x\")")]
        [InlineData("a:b*c?d<e>f|g\"h\\i/j")]
        [InlineData("../../etc/passwd")]
        public void SafeFileName_RemovesSpecialCharacters(string subject)
        {
            string name = MsgConverter.SafeFileName(subject);
            name.IndexOfAny(new[] { ':', '*', '?', '<', '>', '|', '"', '\\', '/' }).Should().Be(-1);
        }
    }
}
