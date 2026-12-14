using System;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Opakowanie <see cref="PasswordHasher{TUser}"/> z ASP.NET Core (shared framework, bez pełnego Identity).
    /// Format v3: PBKDF2 HMAC-SHA512, sól 128 bit, liczba iteracji wg domyślnych <see cref="PasswordHasherOptions"/>.
    /// </summary>
    public class AppPasswordHasher : IAppPasswordHasher
    {
        private readonly IPasswordHasher<AppUser> inner;

        public AppPasswordHasher()
            : this(new PasswordHasher<AppUser>(Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
            })))
        {
        }

        public AppPasswordHasher(IPasswordHasher<AppUser> inner)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public void SetPassword(AppUser user, string password)
        {
            ArgumentNullException.ThrowIfNull(user);
            if (string.IsNullOrEmpty(password))
            {
                throw new ArgumentException("The password cannot be empty.", nameof(password));
            }

            user.PasswordHash = inner.HashPassword(user, password);
            user.SecurityStamp = AppUser.NewSecurityStamp();
            user.UpdatedAt = DateTime.UtcNow;
        }

        public PasswordCheckResult VerifyPassword(AppUser user, string password)
        {
            ArgumentNullException.ThrowIfNull(user);
            if (string.IsNullOrEmpty(user.PasswordHash) || password == null)
            {
                return PasswordCheckResult.Failed;
            }

            PasswordVerificationResult result;
            try
            {
                result = inner.VerifyHashedPassword(user, user.PasswordHash, password);
            }
            catch (FormatException)
            {
                // Uszkodzony lub obcy format hasha: traktujemy jak błędne hasło.
                return PasswordCheckResult.Failed;
            }

            switch (result)
            {
                case PasswordVerificationResult.Success:
                    return PasswordCheckResult.Success;
                case PasswordVerificationResult.SuccessRehashNeeded:
                    user.PasswordHash = inner.HashPassword(user, password);
                    user.UpdatedAt = DateTime.UtcNow;
                    return PasswordCheckResult.SuccessRehashed;
                default:
                    return PasswordCheckResult.Failed;
            }
        }
    }
}
