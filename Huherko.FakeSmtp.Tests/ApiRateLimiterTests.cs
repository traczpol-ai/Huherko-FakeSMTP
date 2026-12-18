using System;
using System.Linq;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Http;
using Xunit;

namespace Huherko.FakeSmtp.Tests
{
    public class ApiRateLimiterTests
    {
        private sealed class Clock : TimeProvider
        {
            public DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => Now;
        }

        [Fact]
        public void AllowsUpToTheLimit_ThenRefusesWithRetryAfter()
        {
            var clock = new Clock();
            var limiter = new ApiRateLimiter(clock);

            for (int i = 0; i < 5; i++)
            {
                limiter.TryAcquire("u:a", 5, out _).Should().BeTrue();
            }

            limiter.TryAcquire("u:a", 5, out int retry).Should().BeFalse();
            retry.Should().BeInRange(1, 60);
        }

        [Fact]
        public void KeysAreIndependent_AndZeroMeansNoLimit()
        {
            var limiter = new ApiRateLimiter(new Clock());
            for (int i = 0; i < 3; i++)
            {
                limiter.TryAcquire("u:a", 3, out _).Should().BeTrue();
            }

            limiter.TryAcquire("u:a", 3, out _).Should().BeFalse();
            limiter.TryAcquire("u:b", 3, out _).Should().BeTrue();
            for (int i = 0; i < 1000; i++)
            {
                limiter.TryAcquire("u:c", 0, out _).Should().BeTrue();
            }
        }

        [Fact]
        public void WindowSlides_RequestsAreAllowedAgainAfterAMinute()
        {
            var clock = new Clock();
            var limiter = new ApiRateLimiter(clock);
            for (int i = 0; i < 4; i++)
            {
                limiter.TryAcquire("k", 4, out _).Should().BeTrue();
            }

            limiter.TryAcquire("k", 4, out _).Should().BeFalse();
            clock.Now = clock.Now.AddSeconds(30);
            limiter.TryAcquire("k", 4, out _).Should().BeFalse("the first requests are still inside the window");
            clock.Now = clock.Now.AddSeconds(35);
            limiter.TryAcquire("k", 4, out _).Should().BeTrue();
        }

        [Fact]
        public void IdleKeysAreRemoved()
        {
            var clock = new Clock();
            var limiter = new ApiRateLimiter(clock);
            for (int i = 0; i < 50; i++)
            {
                limiter.TryAcquire("ip:" + i, 10, out _);
            }

            limiter.TrackedKeys.Should().Be(50);
            clock.Now = clock.Now.AddMinutes(5);
            limiter.TryAcquire("fresh", 10, out _);
            limiter.TrackedKeys.Should().Be(1);
        }

        [Fact]
        public async System.Threading.Tasks.Task ConcurrentCallers_NeverExceedTheLimit()
        {
            var limiter = new ApiRateLimiter(new Clock());
            int allowed = 0;
            await System.Threading.Tasks.Task.WhenAll(System.Linq.Enumerable.Range(0, 16).Select(_ => System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < 200; i++)
                {
                    if (limiter.TryAcquire("shared", 100, out _))
                    {
                        System.Threading.Interlocked.Increment(ref allowed);
                    }
                }
            })));
            allowed.Should().Be(100);
        }
    }
}
