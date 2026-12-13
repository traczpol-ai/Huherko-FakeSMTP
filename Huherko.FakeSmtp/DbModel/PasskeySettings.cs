using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// ADR-078: globalne ustawienia passkeys ustalane przez administratora. Jeden wiersz (<see cref="SingletonId"/>); brak wiersza
    /// znaczy: wymaganie globalne wyłączone. Wymaganie efektywne konta = globalne LUB flaga konta (<see cref="AppUser.PasskeyRequired"/>).
    /// </summary>
    public class PasskeySettings
    {
        public const int SingletonId = 1;

        public int Id { get; set; } = SingletonId;

        /// <summary>Passkey wymagany od wszystkich kont lokalnych z rolą User (nie od administratora, kont Entra ani tokenów API).</summary>
        public bool RequireForAllLocalUsers { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
