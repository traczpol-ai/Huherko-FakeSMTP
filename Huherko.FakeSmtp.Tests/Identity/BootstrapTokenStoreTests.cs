using System;
using System.IO;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Identity;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    public class BootstrapTokenStoreTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "fakesmtp-token-" + Guid.NewGuid().ToString("N"));
        private readonly BootstrapTokenStore store;

        public BootstrapTokenStoreTests()
        {
            store = new BootstrapTokenStore(Path.Combine(dir, BootstrapTokenStore.DefaultFileName));
        }

        public void Dispose()
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void BeforeGenerate_NothingIsValid()
        {
            store.IsActive.Should().BeFalse();
            store.Validate("anything").Should().BeFalse();
            store.Validate(null).Should().BeFalse();
        }

        [Fact]
        public void Generate_WritesTokenToFileAndValidatesIt()
        {
            string token = store.Generate();

            token.Length.Should().BeGreaterThanOrEqualTo(43, "32 bajty losowe w base64url");
            File.ReadAllText(store.FilePath).Trim().Should().Be(token);
            store.IsActive.Should().BeTrue();
            store.Validate(token).Should().BeTrue();
            store.Validate(token + "x").Should().BeFalse();
            store.Validate(token.ToUpperInvariant() == token ? token.ToLowerInvariant() : token.ToUpperInvariant()).Should().BeFalse();
        }

        [Fact]
        public void Generate_FileIsReadableOnlyByOwner_OnUnix()
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "Test uprawnień plików POSIX nie dotyczy Windows.");
            store.Generate();

            if (OperatingSystem.IsWindows()) return; // dla analizatora CA1416; test i tak pominięty wyżej
            File.GetUnixFileMode(store.FilePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        [Fact]
        public void Invalidate_RejectsTokenAndDeletesFile()
        {
            string token = store.Generate();

            store.Invalidate();

            store.Validate(token).Should().BeFalse("token jest jednorazowy");
            store.IsActive.Should().BeFalse();
            File.Exists(store.FilePath).Should().BeFalse();
        }

        [Fact]
        public void Regenerate_InvalidatesPreviousToken()
        {
            string first = store.Generate();
            string second = store.Generate();

            first.Should().NotBe(second);
            store.Validate(first).Should().BeFalse();
            store.Validate(second).Should().BeTrue();
        }
    }
}
