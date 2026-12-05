using System;
using AwesomeAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    public class AppPasswordHasherTests
    {
        private const string Password = "Poprawne-Haslo-123!";
        private readonly AppPasswordHasher hasher = new AppPasswordHasher();

        [Fact]
        public void SetPassword_StoresIdentityV3HashNotPlaintext()
        {
            var user = new AppUser { UserName = "jan" };

            hasher.SetPassword(user, Password);

            user.PasswordHash.Should().NotBeNullOrEmpty();
            user.PasswordHash.Should().NotContain(Password);
            byte[] decoded = Convert.FromBase64String(user.PasswordHash);
            decoded[0].Should().Be(0x01, "format v3 (PBKDF2) zaczyna się od bajtu 0x01");
        }

        [Fact]
        public void SetPassword_SamePasswordTwice_UsesDifferentSalt()
        {
            var a = new AppUser { UserName = "a" };
            var b = new AppUser { UserName = "b" };

            hasher.SetPassword(a, Password);
            hasher.SetPassword(b, Password);

            a.PasswordHash.Should().NotBe(b.PasswordHash);
        }

        [Fact]
        public void SetPassword_ChangesSecurityStamp()
        {
            var user = new AppUser { UserName = "jan" };
            string before = user.SecurityStamp;

            hasher.SetPassword(user, Password);

            user.SecurityStamp.Should().NotBe(before);
            user.UpdatedAt.Should().NotBeNull();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void SetPassword_EmptyPassword_Throws(string password)
        {
            var user = new AppUser { UserName = "jan" };

            Action act = () => hasher.SetPassword(user, password);

            act.Should().Throw<ArgumentException>();
            user.PasswordHash.Should().BeNull();
        }

        [Fact]
        public void VerifyPassword_Correct_Succeeds()
        {
            var user = new AppUser { UserName = "jan" };
            hasher.SetPassword(user, Password);

            hasher.VerifyPassword(user, Password).Should().Be(PasswordCheckResult.Success);
        }

        [Theory]
        [InlineData("zle-haslo")]
        [InlineData("poprawne-haslo-123!")]
        [InlineData("")]
        [InlineData(null)]
        public void VerifyPassword_Wrong_Fails(string attempt)
        {
            var user = new AppUser { UserName = "jan" };
            hasher.SetPassword(user, Password);

            hasher.VerifyPassword(user, attempt).Should().Be(PasswordCheckResult.Failed);
        }

        [Fact]
        public void VerifyPassword_UserWithoutPassword_Fails()
        {
            var user = new AppUser { UserName = "jan" };

            hasher.VerifyPassword(user, Password).Should().Be(PasswordCheckResult.Failed);
            hasher.VerifyPassword(user, "").Should().Be(PasswordCheckResult.Failed);
        }

        [Theory]
        [InlineData("plaintext-haslo")]
        [InlineData("AQAAAA==")]
        public void VerifyPassword_CorruptOrPlaintextHash_Fails(string storedHash)
        {
            var user = new AppUser { UserName = "jan", PasswordHash = storedHash };

            hasher.VerifyPassword(user, storedHash).Should().Be(PasswordCheckResult.Failed);
        }

        [Fact]
        public void VerifyPassword_LegacyV2Hash_SucceedsAndRehashesToV3()
        {
            var v2 = new PasswordHasher<AppUser>(Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2,
            }));
            var user = new AppUser { UserName = "jan" };
            user.PasswordHash = v2.HashPassword(user, Password);
            string oldHash = user.PasswordHash;

            hasher.VerifyPassword(user, Password).Should().Be(PasswordCheckResult.SuccessRehashed);

            user.PasswordHash.Should().NotBe(oldHash);
            Convert.FromBase64String(user.PasswordHash)[0].Should().Be(0x01);
            hasher.VerifyPassword(user, Password).Should().Be(PasswordCheckResult.Success);
        }
    }
}
