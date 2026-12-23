namespace Huherko.FakeSmtp.ApiModel
{
    /// <summary>Attachment of a message in the flat list (GET api/messages/{id}/attachments).</summary>
    public class MessageAttachment
    {
        /// <summary>Identifier of the MIME part (for api/messages/{id}/part/{partId}/content).</summary>
        public string PartId { get; set; }

        public string FileName { get; set; }

        public string ContentType { get; set; }

        public string ContentId { get; set; }

        public bool IsInline { get; set; }

        /// <summary>Approximate size of the part in bytes (as encoded in the message).</summary>
        public int Size { get; set; }

        /// <summary>Relative address of the download (needs the same authentication as the rest of the API).</summary>
        public string Url { get; set; }
    }
}
