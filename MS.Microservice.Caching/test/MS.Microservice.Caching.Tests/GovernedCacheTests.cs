using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Caching;
using Xunit;

public sealed class GovernedCacheTests
{
    [Fact]
    public async Task StringKeyLoadsFreshAndInvalidatesItsNewPhysicalKey()
    {
        using var services = Services();
        var cache = services.GetRequiredService<IGovernedCache>();
        var backend = services.GetRequiredService<HybridCache>();
        const string original = "MS.Microservice/test.v1/dba475a631e522810af2c5c26bdd70a388543aee1cd949711fd2f46fa3f632db";
        await backend.SetAsync(original, "existing");

        var key = cache.CreateKey<string>("test.v1", "owner", "sample");
        Assert.NotEqual(original, key.Value);
        Assert.Equal("current", await cache.GetOrCreateAsync(key, static _ => ValueTask.FromResult("current")));
        await cache.RemoveAsync(key);
        Assert.Equal("updated", await cache.GetOrCreateAsync(key, static _ => ValueTask.FromResult("updated")));
    }

    [Fact]
    public void UnicodeLengthsAndGenericTypeNamesMatchTheOriginalKeyFormat()
    {
        using var services = Services();
        var cache = services.GetRequiredService<IGovernedCache>();
        var scope = new string('界', 253) + ":🙂";
        var id = new string('文', 509) + "\0🚀";
        var type = typeof(Dictionary<string, List<int?>>).FullName!;
        var identity = $"{type.Length}:{type}{scope.Length}:{scope}{id.Length}:{id}";
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));

        var key = cache.CreateKey<Dictionary<string, List<int?>>>("old.v2", scope, id, CachePolicy.Bypass);
        Assert.Equal($"MS.Microservice/old.v2/{expected}", key.Value);
        Assert.Same(CachePolicy.Bypass, key.Policy);
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.CreateKey<int>("old.v2", scope + "x", id));
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.CreateKey<int>("old.v2", scope, id + "x"));
    }

    [Fact]
    public void InvalidUtf16InEitherIdentityFieldIsRejected()
    {
        using var services = Services();
        var cache = services.GetRequiredService<IGovernedCache>();
        Assert.Throws<EncoderFallbackException>(() => cache.CreateKey<int>("test.v1", "\ud800", "id"));
        Assert.Throws<EncoderFallbackException>(() => cache.CreateKey<int>("test.v1", "scope", new string('x', 500) + "\udc00"));
    }

    [Fact]
    public async Task EmptyNullAndDefaultValuesAreCachedAndKeysIsolateScopeTypeAndSeparators()
    {
        using var services = Services();
        var cache = services.GetRequiredService<IGovernedCache>();
        await Check(cache.CreateKey<string?>("test.v1", "owner", "null"), null);
        await Check(cache.CreateKey<string>("test.v1", "owner", "empty"), "");
        await Check(cache.CreateKey<int>("test.v1", "owner", "zero"), 0);
        await Check(cache.CreateKey<bool>("test.v1", "owner", "false"), false);
        await Check(cache.CreateKey<int[]>("test.v1", "owner", "array"), []);
        Assert.NotEqual(cache.CreateKey<int>("test.v1", "a:b", "c").Value, cache.CreateKey<int>("test.v1", "a", "b:c").Value);
        Assert.NotEqual(cache.CreateKey<int>("test.v1", "a", "id").Value, cache.CreateKey<string>("test.v1", "a", "id").Value);
        Assert.NotEqual(cache.CreateKey<int>("test.v1", "A", "id").Value, cache.CreateKey<int>("test.v1", "a", "id").Value);
        async Task Check<T>(CacheKey<T> key, T value)
        {
            var calls = 0;
            ValueTask<T> Load(CancellationToken _)
            {
                calls++;
                return ValueTask.FromResult(value);
            }
            await cache.GetOrCreateAsync(key, Load);
            await cache.GetOrCreateAsync(key, Load);
            Assert.Equal(1, calls);
        }
    }
    [Fact]
    public async Task ConcurrentMissesCoalesceAndRemoveReloadsWithoutCachingFailures()
    {
        using var services = Services();
        var cache = services.GetRequiredService<IGovernedCache>();
        var key = cache.CreateKey<string>("test.v1", "scope", "item");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async ValueTask<string> Load(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            await release.Task.WaitAsync(token);
            return "value";
        }
        var reads = Enumerable.Range(0, 32).Select(_ => cache.GetOrCreateAsync(key, Load).AsTask()).ToArray();
        release.SetResult();
        Assert.All(await Task.WhenAll(reads), value => Assert.Equal("value", value));
        Assert.Equal(1, calls);
        await cache.RemoveAsync(key);
        await Assert.ThrowsAsync<IOException>(() => cache.GetOrCreateAsync(key, _ => ValueTask.FromException<string>(new IOException())).AsTask());
        Assert.Equal("value", await cache.GetOrCreateAsync(key, Load));
        Assert.Equal(2, calls);
    }
    [Fact]
    public async Task LoadBudgetBoundsDistinctMissesAndReleasesAfterFailureCancellationAndBypass()
    {
        using var services = Services(options => options.MaximumConcurrentLoads = 1);
        var cache = services.GetRequiredService<IGovernedCache>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetOrCreateAsync(cache.CreateKey<int>("test.v1", "s", "one"), async token =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            throw new IOException();
        }).AsTask();
        await entered.Task;
        await Assert.ThrowsAsync<CacheLoadLimitException>(() => cache.GetOrCreateAsync(cache.CreateKey<int>("test.v1", "s", "two"), _ => ValueTask.FromResult(2)).AsTask());
        release.SetResult();
        await Assert.ThrowsAsync<IOException>(() => first);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => cache.GetOrCreateAsync(cache.CreateKey<int>("test.v1", "s", "canceled"), _ => ValueTask.FromResult(0), cancellation.Token));
        Assert.Equal(3, await cache.GetOrCreateAsync(cache.CreateKey<int>("test.v1", "s", "three"), _ => ValueTask.FromResult(3)));
        var policy = CachePolicy.Bypass;
        var bypassKey = cache.CreateKey<int>("test.v1", "s", "bypass", policy);
        var calls = 0;
        for (var index = 0; index < 2; index++)
        {
            Assert.Equal(++calls, await cache.GetOrCreateAsync(bypassKey, calls, static (value, _) => ValueTask.FromResult(value)));
        }
    }
    [Fact]
    public async Task DisabledRegistrationSkipsBackendAndInvalidPolicyAndForeignKeysAreRejected()
    {
        using var services = Services(options => options.Enabled = false);
        Assert.Null(services.GetService<HybridCache>());
        var cache = services.GetRequiredService<IGovernedCache>();
        var key = cache.CreateKey<int>("test.v1", "s", "id");
        var calls = 0;
        for (var index = 0; index < 2; index++)
        {
            await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult(++calls));
        }

        Assert.Equal(2, calls);
        Assert.Throws<ArgumentOutOfRangeException>("expiration", () => new CachePolicy(TimeSpan.Zero, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("localExpiration", () => new CachePolicy(TimeSpan.FromSeconds(1), TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("localExpiration", () => new CachePolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)));
        using var other = Services(options => options.ApplicationName = "other");
        Assert.Throws<ArgumentException>(() => other.GetRequiredService<IGovernedCache>().GetOrCreateAsync(key, _ => ValueTask.FromResult(0)));
    }
    [Fact]
    public async Task FailingLoadCounterListenerDoesNotConsumeFutureSourceCapacity()
    {
        const string region = "listener-failure.v1";
        using var services = Services(options => options.MaximumConcurrentLoads = 1);
        var cache = services.GetRequiredService<IGovernedCache>();
        var failingKey = cache.CreateKey<int>(region, "scope", "first");
        var nextKey = cache.CreateKey<int>(region, "scope", "second");
        var observerError = new InvalidOperationException("The measurement listener failed.");
        var factoryCalls = 0;
        var durations = 0;

        using (var listener = new MeterListener())
        {
            listener.InstrumentPublished = (instrument, owner) =>
            {
                if (instrument.Meter.Name == GovernedCache.MeterName
                    && instrument.Name is "cache.source.loads" or "cache.source.duration")
                {
                    owner.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                if (tags.Length == 1 && Equals(tags[0].Value, region))
                {
                    throw observerError;
                }
            });
            listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
            {
                if (tags.Length == 1 && Equals(tags[0].Value, region))
                {
                    Interlocked.Increment(ref durations);
                }
            });
            listener.Start();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                cache.GetOrCreateAsync(failingKey, Load).AsTask());
            Assert.Same(observerError, error);
            Assert.Equal(0, factoryCalls);
            Assert.Equal(0, durations);
        }

        Assert.Equal(1, await cache.GetOrCreateAsync(nextKey, Load));
        Assert.Equal(2, await cache.GetOrCreateAsync(failingKey, Load));
        Assert.Equal(2, factoryCalls);

        ValueTask<int> Load(CancellationToken token) => ValueTask.FromResult(++factoryCalls);
    }

    private static ServiceProvider Services(Action<CachingOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddGovernedCaching(configure);
        return services.BuildServiceProvider();
    }
}
