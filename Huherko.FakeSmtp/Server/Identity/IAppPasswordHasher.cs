using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Identity
{
    public enum PasswordCheckResult
    {
        Failed,
        Success,

        /// <summary>Hasło poprawne, a hash został przeliczony nowszym algorytmem/parametrami; zapisz użytkownika.</summary>
        SuccessRehashed,
    }

    /// <summary>Hashowanie i weryfikacja haseł <see cref="AppUser"/> (ADR-002).</summary>
    public interface IAppPasswordHasher
    {
        /// <summary>Ustawia nowy hash hasła i nowy <see cref="AppUser.SecurityStamp"/>.</summary>
        void SetPassword(AppUser user, string password);

        PasswordCheckResult VerifyPassword(AppUser user, string password);
    }
}
