using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Reguły loginu pierwszego administratora (bootstrap, odzyskiwanie). Plik bez zależności od reszty programu,
    /// bo jest też kompilowany do akcji niestandardowych instalatora MSI (deploy/windows/msi, .NET Framework 4.7.2),
    /// które sprawdzają login w kreatorze i przy cichej instalacji przed jakąkolwiek zmianą w systemie.
    /// </summary>
    public static class AdminLoginPolicy
    {
        public const int MaxLoginLength = 64;

        // Litery, cyfry oraz . _ - @ ; bez spacji i znaków sterujących.
        private static readonly Regex LoginPattern = new Regex(@"^[\p{L}\p{N}._@-]+$", RegexOptions.CultureInvariant);

        public static IReadOnlyList<string> Validate(string login)
        {
            var errors = new List<string>();
            string trimmed = login?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                errors.Add("Login administratora jest wymagany.");
            }
            else
            {
                if (trimmed.Length > MaxLoginLength)
                {
                    errors.Add($"Login może mieć najwyżej {MaxLoginLength} znaków.");
                }

                if (!LoginPattern.IsMatch(trimmed))
                {
                    errors.Add("Login może zawierać tylko litery, cyfry oraz znaki . _ - @ (bez spacji).");
                }
            }

            return errors;
        }
    }
}
