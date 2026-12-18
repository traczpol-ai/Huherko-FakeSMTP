using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Http
{
    /// <summary>
    /// S8-005: sliding window request counter (one minute, ten second buckets) per key. A key is the signed-in account (cookie or API token)
    /// or, for requests without an identity, the client address. Thread safe; state is kept in memory only (a restart resets it).
    /// </summary>
    public sealed class ApiRateLimiter
    {
        public const int BucketSeconds = 10;
        public const int Buckets = 6;

        private sealed class Window
        {
            public readonly object Gate = new();
            public readonly long[] Starts = new long[Buckets];
            public readonly int[] Counts = new int[Buckets];
            public long LastSeen;
        }

        private readonly ConcurrentDictionary<string, Window> windows = new();
        private readonly TimeProvider clock;
        private long nextCleanup;

        public ApiRateLimiter(TimeProvider clock = null) => this.clock = clock ?? TimeProvider.System;

        /// <summary>Counts one request. Returns true when it is allowed; otherwise <paramref name="retryAfterSeconds"/> tells when the oldest bucket expires.</summary>
        public bool TryAcquire(string key, int limitPerMinute, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            if (limitPerMinute <= 0)
            {
                return true;
            }

            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            Cleanup(now);
            Window w = windows.GetOrAdd(key, _ => new Window());
            lock (w.Gate)
            {
                long bucketStart = now - (now % BucketSeconds);
                int slot = (int)((bucketStart / BucketSeconds) % Buckets);
                if (w.Starts[slot] != bucketStart)
                {
                    w.Starts[slot] = bucketStart;
                    w.Counts[slot] = 0;
                }

                long oldestAllowed = bucketStart - ((Buckets - 1) * BucketSeconds);
                int total = 0;
                long oldest = long.MaxValue;
                for (int i = 0; i < Buckets; i++)
                {
                    if (w.Starts[i] >= oldestAllowed && w.Counts[i] > 0)
                    {
                        total += w.Counts[i];
                        oldest = Math.Min(oldest, w.Starts[i]);
                    }
                }

                w.LastSeen = now;
                if (total >= limitPerMinute)
                {
                    retryAfterSeconds = (int)Math.Max(1, oldest + (Buckets * BucketSeconds) - now);
                    return false;
                }

                w.Counts[slot]++;
                return true;
            }
        }

        public int TrackedKeys => windows.Count;

        private void Cleanup(long now)
        {
            long due = System.Threading.Interlocked.Read(ref nextCleanup);
            if (now < due || System.Threading.Interlocked.CompareExchange(ref nextCleanup, now + 60, due) != due)
            {
                return;
            }

            foreach (var kv in windows.ToArray())
            {
                if (now - kv.Value.LastSeen > Buckets * BucketSeconds)
                {
                    windows.TryRemove(kv.Key, out _);
                }
            }
        }
    }
}
