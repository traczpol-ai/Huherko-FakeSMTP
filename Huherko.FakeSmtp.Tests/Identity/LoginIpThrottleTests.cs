using System;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Identity;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Security re-audit RA-007: failed sign-ins are limited per source address before the per-account counter.</summary>
    public class LoginIpThrottleTests
    {
        [Fact]
        public void Address_IsBlocked_AfterMaxFailures_AndFreedAfterTheWindow()
        {
            string ip = "203.0.113." + Random.Shared.Next(1, 250);
            DateTime start = new DateTime(2026, 12, 17, 6, 0, 0, DateTimeKind.Utc);

            for (int i = 0; i < LoginIpThrottle.MaxFailures - 1; i++)
            {
                LoginIpThrottle.RegisterFailure(ip, start);
            }

            LoginIpThrottle.IsBlocked(ip, start).Should().BeFalse();
            LoginIpThrottle.RegisterFailure(ip, start);
            LoginIpThrottle.IsBlocked(ip, start).Should().BeTrue();
            LoginIpThrottle.IsBlocked(ip, start + LoginIpThrottle.Window + TimeSpan.FromSeconds(1)).Should().BeFalse();
        }

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("::1")]
        [InlineData("::ffff:127.0.0.1")]
        [InlineData(null)]
        public void LoopbackAndUnknownAddresses_AreNeverBlocked(string ip)
        {
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < LoginIpThrottle.MaxFailures * 2; i++)
            {
                LoginIpThrottle.RegisterFailure(ip, now);
            }

            LoginIpThrottle.IsBlocked(ip, now).Should().BeFalse();
        }
    }
}
