using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Rnwood.SmtpServer.Extensions.Auth;
using Serilog;

namespace Huherko.FakeSmtp.Server.SmtpAuth
{
    /// <summary>Skąd pochodzi konto, które przeszło SMTP AUTH.</summary>
    public enum SmtpAuthSource
    {
        None,

        /// <summary>Konto z bazy (hash PBKDF2, blokada wspólna z Web/IMAP/POP3).</summary>
        DatabaseAccount,

        /// <summary>Przestarzała lista <c>ServerOptions.Users</c> z hasłami jawnym tekstem.</summary>
        LegacyConfigUser,
    }

    /// <summary>
    /// O3 (ADR-040): SMTP AUTH hasłem (PLAIN, LOGIN, CRAM-MD5). Najpierw konta z bazy: jeśli login jest kontem z bazy,
    /// decyduje wyłącznie ono (PLAIN/LOGIN przez <see cref="IAccountService"/>; konto wyłączone, zablokowane albo
    /// z wymuszoną zmianą hasła nie przechodzi; CRAM-MD5 jest dla niego odrzucany, bo wymaga hasła jawnym tekstem).
    /// Dopiero login spoza bazy jest sprawdzany na przestarzałej liście <c>ServerOptions.Users</c> (zgodność wstecz;
    /// diagnostyka ostrzega, gdy lista zawiera hasła).
    /// </summary>
    public static class SmtpPasswordAuthenticator
    {
        public const string Channel = "SMTP";

        private static readonly ILogger Log = Serilog.Log.ForContext(typeof(SmtpPasswordAuthenticator));

        public static async Task<SmtpAuthSource> ValidateAsync(IAccountService accounts, FakeSmtpDbContext dbContext,
            IAuthenticationCredentialsCanValidateWithPassword credentials, IEnumerable<UserOptions> legacyUsers, string clientAddress,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(credentials);
            string userName = credentials.Username;
            string normalized = AppUser.NormalizeUserName(userName);

            bool isAccount = accounts != null && dbContext != null && !string.IsNullOrEmpty(normalized)
                && await dbContext.AppUsers.AsNoTracking().AnyAsync(u => u.NormalizedUserName == normalized, cancellationToken);
            if (isAccount)
            {
                if (credentials is not UsernameAndPasswordAuthenticationCredentials plain)
                {
                    Log.Warning("SMTP AUTH {Type} refused for database account: only PLAIN and LOGIN are supported (passwords are stored as hashes). ClientAddress: {ClientAddress}",
                        credentials.Type, clientAddress);
                    return SmtpAuthSource.None;
                }

                LoginResult result = await accounts.CheckPasswordSignInAsync(userName, plain.Password, Channel, clientAddress, cancellationToken);
                if (!result.Succeeded)
                {
                    return SmtpAuthSource.None;
                }

                if (result.User.MustChangePassword)
                {
                    Log.Warning("SMTP AUTH refused for account {UserId}: password change required (sign in to the web UI first)", result.User.Id);
                    return SmtpAuthSource.None;
                }

                return SmtpAuthSource.DatabaseAccount;
            }

            UserOptions legacy = legacyUsers?.FirstOrDefault(u => u?.Username != null
                && u.Username.Equals(userName, StringComparison.OrdinalIgnoreCase));
            if (legacy != null && !string.IsNullOrEmpty(legacy.Password) && credentials.ValidateResponse(legacy.Password))
            {
                Log.Warning("SMTP AUTH accepted for legacy ServerOptions.Users entry {UserName} (plaintext password in settings; create a database account instead)", userName);
                return SmtpAuthSource.LegacyConfigUser;
            }

            return SmtpAuthSource.None;
        }

        /// <summary>Czy SMTP AUTH OAuth2 może przyjąć ten login: włączone konto z bazy albo wpis przestarzałej listy.</summary>
        public static async Task<bool> IsKnownUserAsync(FakeSmtpDbContext dbContext, string userName, IEnumerable<UserOptions> legacyUsers,
            CancellationToken cancellationToken = default)
        {
            string normalized = AppUser.NormalizeUserName(userName);
            if (dbContext != null && !string.IsNullOrEmpty(normalized)
                && await dbContext.AppUsers.AsNoTracking().AnyAsync(u => u.NormalizedUserName == normalized && u.IsEnabled, cancellationToken))
            {
                return true;
            }

            return legacyUsers?.Any(u => u?.Username != null && u.Username.Equals(userName, StringComparison.OrdinalIgnoreCase)) == true;
        }
    }
}
