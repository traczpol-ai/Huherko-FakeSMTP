using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Identity;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    public class PasswordPolicyTests
    {
        private readonly PasswordPolicy policy = new PasswordPolicy();

        [Theory]
        [InlineData("Zielony-Most-Nad-Wisla7")]
        [InlineData("korek kawa rower 42")]
        [InlineData("ąęśćżźół-Hasło-2026")]
        public void StrongPassword_IsAccepted(string password)
        {
            policy.Validate(password, "admin").Should().BeEmpty();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Krotkie-1")]
        [InlineData("12345678901")]
        public void TooShortOrEmpty_IsRejected(string password)
        {
            policy.Validate(password, "admin").Should().NotBeEmpty();
        }

        [Theory]
        [InlineData("password1234")]
        [InlineData("PASSWORD1234")]
        [InlineData("administrator")]
        [InlineData("qwerty123456")]
        [InlineData("aaaaaaaaaaaaaaaa")]
        [InlineData("abababababab")]
        [InlineData("123456789012")]
        [InlineData("abcdefghijklmn")]
        [InlineData("qwertyuiopasdf")]
        public void TrivialPassword_IsRejected(string password)
        {
            policy.Validate(password, "someone").Should().NotBeEmpty();
        }

        [Fact]
        public void PasswordContainingLogin_IsRejected()
        {
            policy.Validate("Tadeusz-Bardzo-Dlugie-9", "tadeusz").Should().ContainSingle()
                .Which.Should().Contain("login");
        }

        [Fact]
        public void LeadingOrTrailingSpace_IsRejected()
        {
            policy.Validate(" Zielony-Most-Nad-Wisla7", "admin").Should().NotBeEmpty();
        }

        [Fact]
        public void TooLong_IsRejected()
        {
            policy.Validate(new string('x', 100) + "Yz1!" + new string('q', PasswordPolicy.MaximumLength), "admin")
                .Should().Contain(e => e.Contains(PasswordPolicy.MaximumLength.ToString()));
        }

        [Fact]
        public void Errors_NeverContainThePassword()
        {
            const string password = "password1234";
            policy.Validate(password, "admin").Should().NotContain(e => e.Contains(password));
        }
    }
}
