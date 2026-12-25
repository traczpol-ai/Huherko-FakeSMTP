using System.Text;
using LumiSoft.Net.IMAP;
using LumiSoft.Net.Mail;
using Xunit;

namespace New.LumiSoft.Net.Tests
{
    /// <summary>S8-002: a multipart entity without a usable boundary must parse (as an opaque body) so that IMAP FETCH can answer.</summary>
    public class MimeParsingRobustnessTests
    {
        private static string Msg(string contentType) =>
            "From: f@s8.test\r\nTo: z@s8.test\r\nSubject: eb\r\nMIME-Version: 1.0\r\n" + contentType + "\r\n\r\nx\r\n";

        [Theory]
        [InlineData("Content-Type: multipart/mixed; boundary=\"\"")]
        [InlineData("Content-Type: multipart/mixed")]
        [InlineData("Content-Type: multipart/alternative; boundary=")]
        [InlineData("Content-Type: multipart/related; charset=utf-8")]
        public void MultipartWithoutBoundary_ParsesAndEnvelopeAndStructureCanBeBuilt(string contentType)
        {
            Mail_Message m = Mail_Message.ParseFromByte(Encoding.UTF8.GetBytes(Msg(contentType)));

            Assert.NotNull(m);
            Assert.NotEmpty(IMAP_t_Fetch_r_i_Envelope.ConstructEnvelope(m));
        }

        [Theory]
        [InlineData("Content-Type: tain")]
        [InlineData("Content-Type: ;;;")]
        [InlineData("X-Other: 1")]
        public void ContentTypeThatCannotBeParsed_CountsAsPlainText(string header)
        {
            Mail_Message m = Mail_Message.ParseFromByte(Encoding.UTF8.GetBytes(Msg(header)));

            var text = Assert.IsAssignableFrom<global::LumiSoft.Net.MIME.MIME_b_Text>(m.Body);
            Assert.Equal("text/plain", text.MediaType);
            Assert.Equal("x\r\n", text.Text);
        }

        [Fact]
        public void HeaderThatCannotBeParsed_IsNilInTheEnvelope_AndTheOtherFieldsStay()
        {
            Mail_Message m = Mail_Message.ParseFromByte(Encoding.UTF8.GetBytes("From: f@s8.test\r\nTo: z@s8.t\u0003g\u0007 <, x\r\nSubject: eb\r\n\r\nx\r\n"));

            string envelope = IMAP_t_Fetch_r_i_Envelope.ConstructEnvelope(m);

            Assert.Contains("\"f\" \"s8.test\"", envelope);
            Assert.Contains("eb", envelope);
            Assert.EndsWith(" NIL NIL NIL NIL NIL)", envelope);   // to, cc, bcc, in-reply-to, message-id
        }

        [Fact]
        public void MultipartWithBoundary_StillParsesIntoParts()
        {
            string raw = Msg("Content-Type: multipart/mixed; boundary=\"B\"").Replace("\r\n\r\nx\r\n", "\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nhi\r\n--B--\r\n");
            Mail_Message m = Mail_Message.ParseFromByte(Encoding.UTF8.GetBytes(raw));

            Assert.Single(((global::LumiSoft.Net.MIME.MIME_b_Multipart)m.Body).BodyParts);
        }
    }
}

namespace New.LumiSoft.Net.Tests
{
    /// <summary>S8-003: free text of IMAP status responses (it can echo header values of a received message) must not contain line breaks.</summary>
    public class ImapResponseInjectionTests
    {
        [Fact]
        public void TaggedStatus_TextWithLineBreaks_StaysOnOneLine()
        {
            string s = new global::LumiSoft.Net.IMAP.IMAP_r_ServerStatus("a1", "NO", "bad\r\n* BYE injected\r\na2 OK fake").ToString();

            Assert.Single(s.Split("\r\n", System.StringSplitOptions.RemoveEmptyEntries));
            Assert.EndsWith("\r\n", s);
        }

        [Fact]
        public void UntaggedStatus_TextWithLineBreaks_StaysOnOneLine()
        {
            string s = new global::LumiSoft.Net.IMAP.IMAP_r_u_ServerStatus("BAD", "x\n* OK injected\r").ToString();

            Assert.Single(s.Split("\r\n", System.StringSplitOptions.RemoveEmptyEntries));
        }
    }
}

namespace New.LumiSoft.Net.Tests
{
    public class QuoteStringTests
    {
        [Theory]
        [InlineData("plain", "\"plain\"")]
        [InlineData("a\"b", "\"a\\\"b\"")]
        [InlineData("a\\b", "\"a\\\\b\"")]
        [InlineData("x\r\n Content-Transfer-Encoding: 8bit", "\"x   Content-Transfer-Encoding: 8bit\"")]
        [InlineData("\"already\"", "\"already\"")]
        public void QuoteString_ProducesOneLineQuotedString(string input, string expected)
        {
            Assert.Equal(expected, global::LumiSoft.Net.TextUtils.QuoteString(input));
        }

        [Theory]
        [InlineData("\"a\" NIL \"b\"")]
        [InlineData("\"a\"\"")]
        [InlineData("\"a\\\"")]
        public void QuoteString_ValueThatOnlyLooksQuoted_IsEscapedNotPassedThrough(string input)
        {
            string q = global::LumiSoft.Net.TextUtils.QuoteString(input);

            Assert.StartsWith("\"\\\"", q);
        }
    }
}
