using System;
using System.Linq;
using System.Linq.Expressions;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// ADR-058: wspólne wyrażenie „wiadomość nieprzeczytana dla użytkownika” dla Web/API, IMAP i POP3. Własny stan
    /// użytkownika (<see cref="UserMessageState.IsRead"/>) ma pierwszeństwo, a bez niego obowiązuje stan początkowy
    /// wiadomości (<see cref="Message.IsUnread"/>). Bez użytkownika (TUI, widoki mailboxa) stan jest globalny.
    /// </summary>
    public static class UserReadState
    {
        public static Expression<Func<Message, bool>> Unread(FakeSmtpDbContext dbContext, Guid? userId)
        {
            if (userId == null)
            {
                return m => m.IsUnread;
            }

            Guid uid = userId.Value;
            return m => !(dbContext.UserMessageStates.Where(s => s.UserId == uid && s.MessageId == m.Id)
                .Select(s => s.IsRead).FirstOrDefault() ?? !m.IsUnread);
        }
    }
}
