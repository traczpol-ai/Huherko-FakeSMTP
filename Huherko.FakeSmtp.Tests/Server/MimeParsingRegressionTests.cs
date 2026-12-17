using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Rnwood.SmtpServer;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server
{
    /// <summary>
    /// Testy regresji parsowania poczty przez MimeKit (przejście 4.x -> 5.0: nowy parser, IDN bez dekodowania
    /// w adresach, MimeContentStorage zamiast persistent). Przechodzą na obu wersjach.
    /// </summary>
    public class MimeParsingRegressionTests
    {
        static MimeParsingRegressionTests()
        {
            // Jak w Program.Main: strony kodowe (np. ISO-8859-2) dla nagłówków i treści.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        [Theory]
        [InlineData("jan@xn--bcher-kva.example", "jan@bücher.example")]
        [InlineData("XN--BCHER-KVA.example", "bücher.example")]
        [InlineData("a@xn--zdjcie-y4a.pl, b@xn--mnchen-3ya.de", "a@zdjęcie.pl, b@münchen.de")]
        [InlineData("brak-punycode.example", "brak-punycode.example")]
        [InlineData("axn--abc.example", "axn--abc.example")]
        [InlineData("user@foo-xn--bar.example", "user@foo-xn--bar.example")]
        [InlineData("user@xn--.example", "user@xn--.example")]
        public void PunyCodeReplacer_DecodesWholeLabels(string input, string expected)
        {
            PunyCodeReplacer.DecodePunycode(input).Should().Be(expected);
        }

        private static async Task<DbModel.Message> Receive(string data, params string[] envelopeRecipients)
        {
            var builder = new MemoryMessageBuilder
            {
                From = "sender@example.com",
                Session = new MemorySession(IPAddress.Loopback, DateTime.Now) { ClientName = "client.example" },
            };
            foreach (string recipient in envelopeRecipients.DefaultIfEmpty("rcpt@example.com"))
            {
                builder.Recipients.Add(recipient);
            }

            using (Stream stream = await builder.WriteData())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(data);
                await stream.WriteAsync(bytes);
            }

            IMessage message = await builder.ToMessage();
            return await new MessageConverter(new MimeProcessingService())
                .ConvertAsync(message, message.Recipients.ToArray(), DbModel.MessageAclDataSource.Smtp);
        }

        [Fact]
        public async Task EncodedWordSubjects_AreDecoded()
        {
            var utf8 = await Receive("From: a@example.com\r\nTo: rcpt@example.com\r\n" +
                "Subject: =?UTF-8?B?WmHFvMOzxYLEhyBnxJnFm2zEhSBqYcW6xYQ=?=\r\n\r\nbody\r\n");
            utf8.Subject.Should().Be("Zażółć gęślą jaźń");

            var latin2 = await Receive("From: a@example.com\r\nTo: rcpt@example.com\r\n" +
                "Subject: =?ISO-8859-2?Q?Za=BF=F3=B3=E6_g=EA=B6l=B1?=\r\n\r\nbody\r\n");
            latin2.Subject.Should().Be("Zażółć gęślą");

            var api = new ApiModel.Message(utf8);
            api.Subject.Should().Be("Zażółć gęślą jaźń");
            api.MimeParseError.Should().BeNull();
        }

        [Fact]
        public async Task IdnHeaderRecipients_PunycodeAndUnicode_NormalizeToUnicode()
        {
            var puny = await Receive("From: Nadawca <nadawca@xn--mnchen-3ya.de>\r\nTo: Jan <jan@xn--bcher-kva.example>\r\nCc: ola@xn--bcher-kva.example\r\nSubject: idn\r\n\r\nbody\r\n",
                "jan@xn--bcher-kva.example", "ola@xn--bcher-kva.example", "ukryty@example.com");
            puny.HeaderRecipients.Should().Contain(",jan@bücher.example,").And.Contain(",ola@bücher.example,");

            var api = new ApiModel.Message(puny);
            api.From.Should().Contain("nadawca@münchen.de");
            api.To.Should().ContainSingle().Which.Should().Contain("jan@bücher.example");
            api.Cc.Should().ContainSingle().Which.Should().Contain("ola@bücher.example");
            api.Bcc.Should().Equal("ukryty@example.com");

            var unicode = await Receive("From: a@example.com\r\nTo: jan@bücher.example\r\nSubject: idn\r\n\r\nbody\r\n", "jan@bücher.example");
            unicode.HeaderRecipients.Should().Contain(",jan@bücher.example,");
            new ApiModel.Message(unicode).Bcc.Should().BeEmpty();
        }

        [Fact]
        public async Task MultipartAlternativeWithAttachmentAndInlineImage_IsParsed()
        {
            const string mime =
                "From: a@example.com\r\nTo: rcpt@example.com\r\nSubject: multi\r\nMIME-Version: 1.0\r\n" +
                "Content-Type: multipart/mixed; boundary=\"outer\"\r\n\r\n" +
                "--outer\r\nContent-Type: multipart/related; boundary=\"rel\"\r\n\r\n" +
                "--rel\r\nContent-Type: multipart/alternative; boundary=\"alt\"\r\n\r\n" +
                "--alt\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n" +
                "Zwyk=C5=82y tekst z mi=\r\nękkim z=C5=82amaniem\r\n" +
                "--alt\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>HTML <img src=\"cid:logo@x\"></p>\r\n" +
                "--alt--\r\n" +
                "--rel\r\nContent-Type: image/png\r\nContent-ID: <logo@x>\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
                "iVBORw0KGgo=\r\n--rel--\r\n" +
                "--outer\r\nContent-Type: application/pdf; name=\"raport.pdf\"\r\nContent-Disposition: attachment; filename=\"raport.pdf\"\r\n" +
                "Content-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQK\r\n--outer--\r\n";

            var db = await Receive(mime);
            db.MimeParseError.Should().BeNull();
            db.AttachmentCount.Should().Be(1);

            var api = new ApiModel.Message(db);
            api.HasHtmlBody.Should().BeTrue();
            api.HasPlainTextBody.Should().BeTrue();
            api.MimeMessage.TextBody.Should().Contain("Zwykły tekst z miękkim złamaniem");
            api.MimeMessage.HtmlBody.Should().Contain("cid:logo@x");
            var parts = api.Parts.SelectMany(Flatten).ToList();
            parts.Should().Contain(p => p.ContentId == "logo@x");
            parts.SelectMany(p => p.Attachments ?? new()).Should().Contain(a => a.FileName == "raport.pdf");
        }

        [Fact]
        public async Task MissingClosingBoundary_DoesNotFail()
        {
            var db = await Receive("From: a@example.com\r\nTo: rcpt@example.com\r\nSubject: broken\r\nMIME-Version: 1.0\r\n" +
                "Content-Type: multipart/mixed; boundary=\"b\"\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\nucięta wiadomość\r\n");
            db.Subject.Should().Be("broken");
            var api = new ApiModel.Message(db);
            api.MimeMessage.TextBody.Should().Contain("ucięta wiadomość");
            db.BodyText.Should().Contain("ucięta wiadomość");
        }

        [Fact]
        public async Task NonMimeContent_IsStoredWithoutException()
        {
            var db = await Receive("to nie jest wiadomość MIME\r\nbez nagłówków\r\n");
            db.Should().NotBeNull();
            Action load = () => _ = new ApiModel.Message(db);
            load.Should().NotThrow();
        }

        [Fact]
        public async Task HtmlOnlyMessage_BodyTextIsExtractedForSearch()
        {
            var db = await Receive("From: a@example.com\r\nTo: rcpt@example.com\r\nSubject: html\r\nMIME-Version: 1.0\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n\r\n<html><body><h1>Nagłówek</h1><p>Treść do wyszukania</p></body></html>\r\n");
            db.BodyText.Should().Contain("Treść do wyszukania");
            db.BodyText.Should().NotContain("<p>");
        }

        [Theory]
        [InlineData(40)]
        [InlineData(300)]
        public async Task DeeplyNestedMime_R3_002_IsSummarizedWithinTheJsonDepthLimit(int levels)
        {
            // R3-002: MVC serializes with MaxDepth 32; a message nested far deeper used to make GET api/messages/{id} answer HTTP 500.
            var sb = new StringBuilder("From: a@example.com\r\nTo: rcpt@example.com\r\nSubject: deep\r\nMIME-Version: 1.0\r\n");
            for (int i = 0; i < levels; i++)
            {
                sb.Append("Content-Type: multipart/mixed; boundary=\"b").Append(i).Append("\"\r\n\r\n--b").Append(i).Append("\r\n");
            }

            sb.Append("Content-Type: text/plain\r\n\r\nleaf\r\n");
            for (int i = levels - 1; i >= 0; i--)
            {
                sb.Append("--b").Append(i).Append("--\r\n");
            }

            var db = await Receive(sb.ToString());
            var api = new ApiModel.Message(db);

            var options = new System.Text.Json.JsonSerializerOptions { MaxDepth = 32 };
            Action serialize = () => System.Text.Json.JsonSerializer.Serialize(api, options);
            serialize.Should().NotThrow();
            api.Parts.Should().ContainSingle();
            if (levels > ApiModel.MimeEntityVisitor.MaxSummaryDepth)
            {
                api.Warnings.Should().Contain(w => w.Details.Contains("nests MIME parts deeper"));
            }
        }

        [Fact]
        public void AclNormalizer_AcceptsPunycodeAddressesAsReturnedByMimeKit5()
        {
            // MimeKit 5 nie dekoduje IDN w MailboxAddress.Address - normalizacja ACL musi to zrobić sama.
            var mailbox = MimeKit.MailboxAddress.Parse("jan@xn--bcher-kva.example");
            AclAddressNormalizer.Normalize(mailbox.Address).Address.Should().Be("jan@bücher.example");
        }

        private static System.Collections.Generic.IEnumerable<ApiModel.MessageEntitySummary> Flatten(ApiModel.MessageEntitySummary part)
            => new[] { part }.Concat((part.ChildParts ?? new()).SelectMany(Flatten));
    }
}
