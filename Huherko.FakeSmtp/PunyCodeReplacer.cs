using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp
{
    internal class PunyCodeReplacer
    {

        // Cała etykieta ACE: znaki LDH, z myślnikami wewnątrz (np. xn--bcher-kva). Wcześniej wzorzec kończył się
        // na pierwszym myślniku i psuł domeny typu "bücher" (xn--bcher-kva -> "≆≎≈-kva").
        private static Regex punycodeRegex = new Regex("(?<![a-z0-9-])xn--[a-z0-9-]*[a-z0-9]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string DecodePunycode(string value)
        {
            if (value == null)
            {
                return null;
            }

            return punycodeRegex.Replace(value, (m) =>
            {
                try
                {
                    return new IdnMapping().GetUnicode(m.Value.ToLowerInvariant());
                }
                catch (ArgumentException)
                {
                    return m.Value;
                }
            })
            ;
        }
    }
}