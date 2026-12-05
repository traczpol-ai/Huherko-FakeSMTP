// Etap 16 (ADR-044): nazwa produktu i odnośniki w jednym miejscu.
// Huherko FakeSMTP jest oparty na smtp4dev (licencja BSD 3-Clause). Nazwy smtp4dev
// i jego autorów używamy tylko w atrybucji, nie do promowania tej wersji.
const repositoryUrl = "https://github.com/traczpol-ai/Huherko-FakeSMTP";

export const branding = {
    productName: "Huherko FakeSMTP",
    repositoryUrl,
    helpUrl: `${repositoryUrl}/blob/master/docs/pl/README.md`,
    issuesUrl: `${repositoryUrl}/issues`,
    licenseUrl: `${repositoryUrl}/blob/master/LICENSE.md`,
    upstreamName: "smtp4dev",
    upstreamUrl: "https://github.com/rnwood/smtp4dev",
    upstreamLicense: "BSD 3-Clause",
    upstreamCopyright: "Copyright (c) 2009-2018, smtp4dev project contributors",
};

export default branding;
