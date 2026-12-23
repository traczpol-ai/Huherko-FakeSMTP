using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel.Projections;

/// <summary>Counts of messages of one mailbox, only inside the access rules of the user.</summary>
public class MailboxCountsProjection
{
    public string Name { get; set; }

    /// <summary>Messages of the mailbox inside the access rules.</summary>
    public int Total { get; set; }

    /// <summary>Unread messages of the mailbox inside the access rules.</summary>
    public int Unread { get; set; }

    /// <summary>The same folders as GET /api/messages/folders for this user.</summary>
    public List<FolderCountsProjection> Folders { get; set; } = new List<FolderCountsProjection>();
}

public class FolderCountsProjection
{
    public string Name { get; set; }
    public int Total { get; set; }
    public int Unread { get; set; }
}
