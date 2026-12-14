using System;
using System.Collections.Generic;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>Walidacja nowych haseł użytkowników aplikacji (ADR-004 pkt 4).</summary>
    public interface IPasswordPolicy
    {
        /// <summary>Zwraca listę błędów po polsku; pusta lista oznacza hasło zgodne z polityką.</summary>
        IReadOnlyList<string> Validate(string password, string userName);
    }

    /// <summary>
    /// Polityka haseł: min. <see cref="MinimumLength"/> znaków, limit długości (ochrona przed
    /// kosztownym hashowaniem bardzo długich wejść), odrzucenie haseł trywialnych, powtórzeń
    /// jednego znaku, prostych sekwencji i haseł zawierających login. Komunikaty nigdy nie
    /// zawierają samego hasła.
    /// </summary>
    /// <remarks>
    /// Plik jest też kompilowany do akcji niestandardowych instalatora MSI (deploy/windows/msi, .NET Framework 4.7.2),
    /// żeby kreator i cicha instalacja odrzucały hasło według tych samych reguł co program. Bez zależności od reszty
    /// programu; metody spoza .NET Framework mają tam odpowiedniki (deploy/windows/msi/CustomActions/NetFxPolyfills.cs).
    /// </remarks>
    public class PasswordPolicy : IPasswordPolicy
    {
        public const int MinimumLength = 12;
        public const int MaximumLength = 256;

        // Popularne hasła i ich warianty o długości >= 12 (krótsze odpadają na minimum długości).
        // Porównanie bez rozróżniania wielkości liter.
        private static readonly HashSet<string> TrivialPasswords = new(StringComparer.OrdinalIgnoreCase)
        {
            "password1234", "password12345", "password123!", "passw0rd1234", "Password123!",
            "administrator", "administrator1", "administrator123", "admin1234567", "adminadmin12", "admin@123456",
            "qwertyuiop12", "qwerty123456", "qwertyuiopas", "1qaz2wsx3edc", "1q2w3e4r5t6y", "zaq12wsxcde3",
            "iloveyou1234", "letmein12345", "welcome12345", "changeme1234", "fakesmtp1234", "fakesmtpadmin",
            "haslo1234567", "haslo123456!", "zaq1@wsxcde3", "trustno1trustno1", "football1234", "baseball1234",
            "superuser123", "rootpassword", "defaultpassword", "secretpassword", "mypassword123",
        };

        private static readonly string[] Sequences =
        {
            "01234567890123456789",
            "98765432109876543210",
            "abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz",
            "zyxwvutsrqponmlkjihgfedcbazyxwvutsrqponmlkjihgfedcba",
            "qwertyuiopasdfghjklzxcvbnm",
        };

        public IReadOnlyList<string> Validate(string password, string userName)
        {
            var errors = new List<string>();

            if (string.IsNullOrEmpty(password))
            {
                errors.Add("The password is required.");
                return errors;
            }

            if (password.Length < MinimumLength)
            {
                errors.Add($"The password must have at least {MinimumLength} characters.");
            }

            if (password.Length > MaximumLength)
            {
                errors.Add($"The password can have at most {MaximumLength} characters.");
            }

            if (string.IsNullOrWhiteSpace(password) || password.Trim().Length != password.Length)
            {
                errors.Add("The password cannot start or end with a space.");
            }

            if (password.Any(char.IsControl))
            {
                errors.Add("The password cannot contain control characters.");
            }

            if (TrivialPasswords.Contains(password))
            {
                errors.Add("The password is on the list of trivial passwords.");
            }
            else if (password.Distinct().Count() <= 2)
            {
                errors.Add("The password cannot consist of one or two repeated characters.");
            }
            else if (Sequences.Any(s => s.Contains(password, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add("The password cannot be a simple character sequence.");
            }

            string trimmedUser = userName?.Trim();
            if (!string.IsNullOrEmpty(trimmedUser) && trimmedUser.Length >= 3
                && password.Contains(trimmedUser, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("The password cannot contain the login.");
            }

            return errors;
        }
    }
}
