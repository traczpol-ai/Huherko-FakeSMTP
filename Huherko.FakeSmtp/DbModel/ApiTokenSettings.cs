using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// ADR-076: globalne ustawienia tokenów API ustalane przez administratora. Jeden wiersz (<see cref="SingletonId"/>).
    /// Zmiana dotyczy tylko nowych tokenów; istniejące działają do własnego wygaśnięcia.
    /// </summary>
    public class ApiTokenSettings
    {
        public const int SingletonId = 1;

        /// <summary>Najkrótszy dozwolony token (całkowita długość w znakach).</summary>
        public const int MinTokenLength = 64;

        public const int MaxTokenLength = 128;

        /// <summary>Twardy limit ważności tokenu: jeden rok.</summary>
        public const int HardMaxExpiryDays = 365;

        public int Id { get; set; } = SingletonId;

        /// <summary>Całkowita długość nowych tokenów w znakach (64–128).</summary>
        public int TokenLength { get; set; } = MinTokenLength;

        /// <summary>Ważność w dniach, gdy użytkownik nie poda własnej.</summary>
        public int DefaultExpiryDays { get; set; } = 90;

        /// <summary>Najdłuższa ważność, jaką może wybrać użytkownik (1–365).</summary>
        public int MaxExpiryDays { get; set; } = HardMaxExpiryDays;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
