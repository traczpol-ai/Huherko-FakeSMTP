namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// Wspólne oznaczenia testów charakteryzujących (etap 2 forka multi-user).
    ///
    /// Testy w tym katalogu opisują OBECNE, NIEBEZPIECZNE zachowanie upstream.
    /// Przechodzą dziś celowo. Etap, który naprawia daną lukę, musi odwrócić asercje
    /// (test staje się testem docelowym) i zmienić Category na <see cref="FixedCategory"/>.
    ///
    /// Filtrowanie: dotnet test --filter "Category=SecurityGapCharacterization"
    /// </summary>
    internal static class SecurityGapTraits
    {
        public const string Category = "Category";
        public const string CharacterizationCategory = "SecurityGapCharacterization";
        public const string FixedCategory = "SecurityGapFixed";

        /// <summary>Etap planu (GAP-ANALYSIS.md), w którym test ma zostać odwrócony.</summary>
        public const string ExpectedToChangeIn = "ExpectedToChangeIn";

        /// <summary>Numer wymagania w GAP-ANALYSIS.md.</summary>
        public const string GapRequirement = "GapRequirement";
    }
}
