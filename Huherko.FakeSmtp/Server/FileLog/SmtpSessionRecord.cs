using System;
using System.Collections.Generic;
using Rnwood.SmtpServer;
using Rnwood.SmtpServer.Extensions.Auth;

namespace Huherko.FakeSmtp.Server.FileLog
{
    /// <summary>
    /// ADR-093: a finished SMTP session. Only facts about the connection: the transcript that the Sessions tab shows holds the message
    /// content, the hidden recipients and possibly a password, so it never goes to a file.
    /// </summary>
    internal static class SmtpSessionRecord
    {
        public static FileLogRecord Create(ISession session, int messageCount)
        {
            DateTime start = session.StartDate.ToUniversalTime();
            DateTime end = (session.EndDate ?? DateTime.Now).ToUniversalTime();
            bool failed = session.SessionError != null;
            string client = session.ClientAddress == null ? null : Audit.AuditLog.FormatIp(session.ClientAddress);
            string user = !session.Authenticated ? null : session.AuthenticationCredentials switch
            {
                IAuthenticationCredentialsCanValidateWithPassword password => password.Username,
                IAuthenticationCredentialsCanValidateWithToken token => token.Username,
                _ => null,
            };
            var details = new List<KeyValuePair<string, object>>
            {
                new("start", FileLogRecord.Iso(start)),
                new("duration_ms", (long)Math.Max(0, (end - start).TotalMilliseconds)),
                new("message_count", messageCount),
                new("client_name", session.ClientName),
                new("listener_port", session.LocalEndPoint?.Port),
                new("secure", session.SecureConnection),
                new("authenticated", session.Authenticated),
                new("completed_normally", session.CompletedNormally),
                new("error_type", failed ? session.SessionErrorType.ToString() : null),
                new("error", session.SessionError?.Message),
            };
            return new FileLogRecord
            {
                TimestampUtc = end,
                Log = FileLogNames.SmtpSession,
                Severity = failed ? FileLogSeverity.Warning : FileLogSeverity.Information,
                Action = "smtp.session.completed",
                Outcome = failed ? nameof(Audit.AuditOutcome.Failure) : nameof(Audit.AuditOutcome.Success),
                Message = $"SMTP session from {client} completed: {messageCount} message(s)",
                UserName = user,
                Channel = "SMTP",
                SourceIp = client,
                Details = details,
            };
        }
    }
}
