using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using MimeKit;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server
{
    /// <summary>
    /// Represents an email attachment with its metadata and content.
    /// The consumer is responsible for disposing the Content stream after use.
    /// </summary>
    public class AttachmentInfo
    {
        /// <summary>
        /// Gets or sets the filename of the attachment.
        /// </summary>
        public string FileName { get; set; }
        
        /// <summary>
        /// Gets or sets the MIME content type of the attachment.
        /// </summary>
        public string ContentType { get; set; }
        
        /// <summary>
        /// Gets or sets the content stream of the attachment.
        /// The stream will be disposed by the SMTP client after sending.
        /// </summary>
        public Stream Content { get; set; }
    }

    public interface IFakeSmtpServer
    {
        /// <summary>
        /// Wysyła wiadomość przez relay zgodnie z regułami administratora (ADR-048). <paramref name="overrideRecipients"/>
        /// = ręczny relay na podane adresy (zawsze <see cref="Relay.RelayMode.Manual"/>); <c>null</c> = odbiorcy wiadomości.
        /// </summary>
        RelayResult TryRelayMessage(Message message, MailboxAddress[] overrideRecipients, Relay.RelayMode mode = Relay.RelayMode.Automatic);
        Exception Exception { get; }
        bool IsRunning { get; }
        public IPEndPoint[] ListeningEndpoints { get;  }
        void TryStart();
        void Stop();
        Task DeleteSession(Guid id);

        /// <summary>True while the client of this SMTP session is connected; such a session cannot be deleted.</summary>
        bool IsSessionActive(Guid id);
        Task DeleteAllSessions();
        void Send(IDictionary<string, string> headers, string[] to, string[] cc, string from, string[] envelopeRecipients, string subject, string bodyHtml, IEnumerable<AttachmentInfo> attachments = null);

        /// <summary>ADR-049: wysyłka gotowej wiadomości MIME (surowy EML) z tymi samymi bramkami relay co <see cref="Send"/>.</summary>
        void SendRaw(MimeKit.MimeMessage message, string envelopeFrom, string[] envelopeRecipients);
    }
}