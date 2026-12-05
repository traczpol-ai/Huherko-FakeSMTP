using System;
using System.IO;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Branding
{
    /// <summary>Etap 16 (ADR-044): licencja smtp4dev trafia do wyjścia budowania (i paczki), nazwa produktu w jednym miejscu.</summary>
    public class LicenseAndBrandingTests
    {
        [Fact]
        public void LicenseFile_IsCopiedToBuildOutput_WithUpstreamCopyright()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "LICENSE.md");
            File.Exists(path).Should().BeTrue("LICENSE.md smtp4dev (BSD 3-Clause) musi być obok programu");
            string text = File.ReadAllText(path);
            text.Should().Contain("Copyright (c) 2009-2018, smtp4dev project contributors");
            text.Should().Contain("Neither the name of smtp4dev nor the names of its");
        }

        [Fact]
        public void ProductBranding_UsesOwnNameAndAttributesUpstream()
        {
            ProductBranding.ProductName.Should().Be("Huherko FakeSMTP");
            ProductBranding.ProductName.Should().NotContainEquivalentOf("smtp4dev");
            ProductBranding.UpstreamAttribution.Should().Contain("smtp4dev").And.Contain("BSD 3-Clause");
        }
    }
}
