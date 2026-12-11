namespace Huherko.FakeSmtp.ApiModel
{
    /// <summary>Załącznik wiadomości na płaskiej liście (<c>GET api/messages/{id}/attachments</c>).</summary>
    public class MessageAttachment
    {
        /// <summary>Identyfikator części MIME (do <c>api/messages/{id}/part/{partId}/content</c>).</summary>
        public string PartId { get; set; }

        public string FileName { get; set; }

        public string ContentType { get; set; }

        public string ContentId { get; set; }

        public bool IsInline { get; set; }

        /// <summary>Przybliżony rozmiar części w bajtach (w postaci zakodowanej w wiadomości).</summary>
        public int Size { get; set; }

        /// <summary>Względny adres pobrania (wymaga tego samego uwierzytelnienia co reszta API).</summary>
        public string Url { get; set; }
    }
}
