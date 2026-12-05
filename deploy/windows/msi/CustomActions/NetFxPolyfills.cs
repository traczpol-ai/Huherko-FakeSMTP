#if NETFRAMEWORK
using System;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Metody z .NET Core używane przez współdzielony PasswordPolicy.cs, których brak w .NET Framework 4.7.2
    /// (akcje niestandardowe MSI). Metoda instancyjna ma pierwszeństwo, więc w programie te rozszerzenia nie działają.
    /// </summary>
    internal static class NetFxPolyfills
    {
        public static bool Contains(this string value, string search, StringComparison comparison) =>
            value.IndexOf(search, comparison) >= 0;
    }
}
#endif
