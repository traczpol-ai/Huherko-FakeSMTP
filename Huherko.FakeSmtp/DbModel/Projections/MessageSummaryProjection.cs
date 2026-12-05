using System;

namespace Huherko.FakeSmtp.DbModel.Projections;

public class MessageSummaryProjection
{
    public Guid Id { get; set; }
    public string From { get; set; }
    public string To { get; set; }
    public DateTime ReceivedDate { get; set; }
    public string Subject { get; set; }
    public int AttachmentCount { get; set; }
    public bool IsRelayed { get; set; }
    public string DeliveredTo { get; set; }
    public bool IsUnread { get; set; }
    public bool HasBareLineFeed { get; set; }
    public string MimeMetadata { get; set; }
    public string BodyText { get; set; }

    /// <summary>O1 (ADR-037): adresy nagłówków To/Cc (<c>,a,b,</c>) do filtrowania widocznych odbiorców koperty.</summary>
    public string HeaderRecipients { get; set; }
}