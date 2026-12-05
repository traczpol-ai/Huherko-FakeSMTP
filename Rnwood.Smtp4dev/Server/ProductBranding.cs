namespace Rnwood.Smtp4dev.Server
{
    /// <summary>
    /// Etap 16 (ADR-044): nazwa produktu w tekstach widocznych dla użytkownika (Web UI, Swagger, strona setup).
    /// Program jest oparty na smtp4dev (BSD 3-Clause); nazw technicznych (usługa Windows, Event Log,
    /// katalog danych, cookie, plik wykonywalny, namespace) celowo nie zmieniamy.
    /// </summary>
    public static class ProductBranding
    {
        public const string ProductName = "Huherko FakeSMTP";

        public const string UpstreamAttribution = "Oparte na smtp4dev (licencja BSD 3-Clause, Copyright (c) 2009-2018, smtp4dev project contributors).";
    }
}
