using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel.Projections;

/// <summary>
/// Liczniki wiadomości jednego mailboxa (etap 7, ADR-024), liczone wyłącznie po zakresie ACL użytkownika.
/// </summary>
public class MailboxCountsProjection
{
    public string Name { get; set; }

    /// <summary>Wiadomości mailboxa w zakresie.</summary>
    public int Total { get; set; }

    /// <summary>Nieprzeczytane wiadomości mailboxa w zakresie (<c>IsUnread</c> jest globalne, decyzja nr 2).</summary>
    public int Unread { get; set; }

    /// <summary>Te same foldery co <c>GET /api/messages/folders</c> dla tego użytkownika.</summary>
    public List<FolderCountsProjection> Folders { get; set; } = new List<FolderCountsProjection>();
}

public class FolderCountsProjection
{
    public string Name { get; set; }
    public int Total { get; set; }
    public int Unread { get; set; }
}
