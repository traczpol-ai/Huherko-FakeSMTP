using System;
using System.Collections.Generic;
using MimeKit;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server
{
    public class RelayRecipientResult
    {
        public string Email { get; set; }
        public DateTime RelayDate { get; set; }
    }

    public class RelayResult
    {
        public RelayResult()
        {
        }

        public Dictionary<MailboxAddress, Exception> Exceptions { get; set; } = new Dictionary<MailboxAddress, Exception>();
        public List<RelayRecipientResult> RelayRecipients { get; set; } = new List<RelayRecipientResult>();
        public bool WasRelayed => RelayRecipients.Count > 0;

        /// <summary>
        /// Etap 10b (ADR-028): relay nie był w ogóle próbowany, bo zewnętrzne dostarczanie jest wyłączone
        /// (<see cref="Settings.RelayOptions.Enabled"/> = false) albo nie ma serwera SMTP.
        /// </summary>
        public bool WasBlocked { get; set; }

        /// <summary>Powód blokady dla administratora (bez danych wiadomości).</summary>
        public string BlockedReason { get; set; }

        /// <summary>ADR-048: decyzje reguł relay dla każdego rozpatrzonego odbiorcy (puste, gdy relay był zablokowany wcześniej).</summary>
        public IReadOnlyList<Relay.RelayDecision> Decisions { get; set; } = Array.Empty<Relay.RelayDecision>();

    }
}