using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.ApiModel
{
    /// <summary>
    /// An operation on several selected messages. Each identifier is checked separately against the access rules of the
    /// user; a message outside of them looks the same as one that does not exist.
    /// </summary>
    public class BulkMessageRequest
    {
        /// <summary>Największa liczba wiadomości w jednym żądaniu.</summary>
        public const int MaxIds = 500;

        public Guid[] Ids { get; set; }
    }

    public class BulkRelayRequest : BulkMessageRequest
    {
        /// <summary>Empty = original recipients of each message (as in POST /api/messages/{id}/relay).</summary>
        public string[] OverrideRecipientAddresses { get; set; }
    }

    /// <summary>Marks the given messages as read (read = true, default) or unread.</summary>
    public class BulkMarkReadRequest : BulkMessageRequest
    {
        public bool? Read { get; set; }
    }

    public class BulkMarkReadResult
    {
        public List<Guid> Updated { get; set; } = new();

        /// <summary>Do not exist or are outside of the access of the user (they were not changed).</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    /// <summary>moves or copies messages to a folder of the user.</summary>
    public class BulkMoveRequest : BulkMessageRequest
    {
        public Guid FolderId { get; set; }
    }

    public class BulkMailResult
    {
        public List<Guid> Updated { get; set; } = new();

        /// <summary>Removed from the individual view (second deletion, from Deleted Items).</summary>
        public List<Guid> Removed { get; set; } = new();

        /// <summary>Do not exist or are outside of the access of the user.</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    public class BulkDeleteResult
    {
        public List<Guid> Deleted { get; set; } = new();

        /// <summary>Do not exist or are outside of the access of the user.</summary>
        public List<Guid> NotFound { get; set; } = new();
    }

    public static class BulkRelayStatus
    {
        public const string Relayed = "relayed";
        public const string Blocked = "blocked";
        public const string Failed = "failed";
        public const string NotFound = "notFound";
    }

    public class BulkRelayItemResult
    {
        public Guid Id { get; set; }

        /// <summary>One of the values of BulkRelayStatus.</summary>
        public string Status { get; set; }

        public string Detail { get; set; }
    }

    public class BulkRelayResult
    {
        public List<BulkRelayItemResult> Results { get; set; } = new();
    }
}
