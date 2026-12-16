namespace Huherko.FakeSmtp.Server
{
    /// <summary>Security audit 2026-12 (SA-004): per-message recipient cap (0 = no limit).</summary>
    public static class RecipientLimit
    {
        /// <summary>True when one more recipient would go above <paramref name="max"/>.</summary>
        public static bool IsExceeded(int max, int currentCount) => max > 0 && currentCount >= max;
    }
}
