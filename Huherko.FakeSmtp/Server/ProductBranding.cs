namespace Huherko.FakeSmtp.Server
{
    /// <summary>
    /// Etap 16 (ADR-044), ADR-045: nazwa produktu w tekstach widocznych dla użytkownika (Web UI, Swagger, strona setup).
    /// Nazwa projektu bazowego występuje wyłącznie w atrybucji wymaganej licencją BSD 3-Clause.
    /// </summary>
    public static class ProductBranding
    {
        public const string ProductName = "Huherko FakeSMTP";

        public const string UpstreamAttribution = "Oparte na smtp4dev (licencja BSD 3-Clause, Copyright (c) 2009-2018, smtp4dev project contributors).";
    }
}
