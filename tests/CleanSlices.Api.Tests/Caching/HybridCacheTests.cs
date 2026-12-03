#if (hybrid_cache)
using CleanSlices.Api.Tests.Infrastructure;
#if (fusioncache_redis)
using CleanSlices.Infrastructure;
using Microsoft.AspNetCore.Hosting;
#endif
using Microsoft.Extensions.Caching.Hybrid;
#if (redis)
using Microsoft.Extensions.Caching.Distributed;
#endif
using Microsoft.Extensions.DependencyInjection;
#if (fusioncache_redis)
using System.Diagnostics;
#if (!idempotency && !signalr_redis)
using System.Net;
#endif
using Testcontainers.Redis;
#endif

namespace CleanSlices.Api.Tests.Caching;

public class HybridCacheTests(ApiFactory factory)
{
	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_value_is_created_once_then_read_from_the_cache()
	{
		var cache = factory.Services.GetRequiredService<HybridCache>();
		var key = NewKey();
		var created = 0;

		for (var i = 0; i < 3; i++)
		{
			await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult(++created), cancellationToken: CancellationToken);
		}

		Assert.Equal(1, created);
	}
#if (fusioncache)

	[Fact]
	public async Task The_last_good_value_is_served_when_refreshing_it_fails()
	{
		var cache = factory.Services.GetRequiredService<HybridCache>();
		var key = NewKey();
		var shortLived = new HybridCacheEntryOptions { Expiration = TimeSpan.FromMilliseconds(200) };

		await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult("last good"), shortLived, cancellationToken: CancellationToken);
		await Task.Delay(TimeSpan.FromMilliseconds(500), CancellationToken);
		var value = await cache.GetOrCreateAsync(
			key,
			_ => ValueTask.FromException<string>(new InvalidOperationException("The database is down.")),
			shortLived,
			cancellationToken: CancellationToken);

		Assert.Equal("last good", value);
	}
#endif
#if (redis)

	[Fact]
	public async Task The_distributed_cache_is_Redis()
	{
		var distributed = factory.Services.GetRequiredService<IDistributedCache>();
		var key = NewKey();

		await distributed.SetStringAsync(key, "stored", CancellationToken);

		Assert.Contains("Redis", distributed.GetType().FullName);
		Assert.Equal("stored", await distributed.GetStringAsync(key, CancellationToken));
	}

#if (fusioncache_redis)
	[Fact]
	public async Task A_value_removed_on_one_instance_is_removed_on_the_others()
	{
		// Two instances of the app: each has its own memory, and they share Redis.
		await using var other = factory.AnotherInstance();
		var first = factory.Services.GetRequiredService<HybridCache>();
		var second = other.Services.GetRequiredService<HybridCache>();
		var key = NewKey();

		await first.GetOrCreateAsync(key, _ => ValueTask.FromResult("old"), cancellationToken: CancellationToken);
		Assert.Equal("old", await second.GetOrCreateAsync(key, _ => ValueTask.FromResult("not shared"), cancellationToken: CancellationToken));

		await second.RemoveAsync(key, CancellationToken);

		Assert.Equal("new", await ReadUntilAsync(first, key, "new"));
	}

	[Fact]
	public async Task The_cache_keeps_working_quickly_when_Redis_is_down()
	{
		// A Redis of its own, so stopping it doesn't affect the other tests.
		await using var redis = new RedisBuilder("redis:7.4").Build();
		await redis.StartAsync(CancellationToken);
		await using var instance = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting($"ConnectionStrings:{InfrastructureRegistration.CacheConnectionName}", redis.GetConnectionString());
#if (message_broker)
			ApiFactory.WithoutConsumer(builder);
#endif
		});
		var cache = instance.Services.GetRequiredService<HybridCache>();
		var key = NewKey();

		await redis.StopAsync(CancellationToken);
		var watch = Stopwatch.StartNew();
		var value = await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult("from the database"), cancellationToken: CancellationToken);
		await cache.RemoveAsync(key, CancellationToken);
		watch.Stop();

		Assert.Equal("from the database", value);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Took {watch.Elapsed}.");
#if (!idempotency && !signalr_redis)

		// Only the cache uses Redis, so the instance stays ready.
		using var response = await instance.CreateClient().GetAsync("/health", CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
#endif
	}
#else

	[Fact]
	public async Task A_value_removed_on_one_instance_stays_on_the_others_until_it_expires()
	{
		// Microsoft's HybridCache has no backplane: the other instances keep their copy in memory.
		// FusionCache with Redis (its glue unit) adds one; see docs/caching.md.
		await using var other = factory.AnotherInstance();
		var first = factory.Services.GetRequiredService<HybridCache>();
		var second = other.Services.GetRequiredService<HybridCache>();
		var key = NewKey();

		await first.GetOrCreateAsync(key, _ => ValueTask.FromResult("old"), cancellationToken: CancellationToken);
		await WaitUntilInRedisAsync(key);
		await second.RemoveAsync(key, CancellationToken);

		Assert.Equal("new", await second.GetOrCreateAsync(key, _ => ValueTask.FromResult("new"), cancellationToken: CancellationToken));
		Assert.Equal("old", await first.GetOrCreateAsync(key, _ => ValueTask.FromResult("new"), cancellationToken: CancellationToken));
	}

	// Microsoft's HybridCache can finish writing Redis after GetOrCreateAsync returns: wait for it,
	// or that late write could put the old value back after the removal.
	private async Task WaitUntilInRedisAsync(string key)
	{
		var redis = factory.Services.GetRequiredService<IDistributedCache>();
		var deadline = DateTime.UtcNow.AddSeconds(5);
		while (await redis.GetAsync(key, CancellationToken) is null)
		{
			Assert.True(DateTime.UtcNow < deadline, $"'{key}' never reached Redis.");
			await Task.Delay(50, CancellationToken);
		}
	}
#endif
#if (fusioncache_redis)

	// The other instances hear about the removal asynchronously, so read for a few seconds.
	private static async Task<string> ReadUntilAsync(HybridCache cache, string key, string expected)
	{
		var deadline = DateTime.UtcNow.AddSeconds(5);
		while (true)
		{
			var value = await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult(expected), cancellationToken: CancellationToken);
			if (value == expected || DateTime.UtcNow >= deadline)
			{
				return value;
			}

			await Task.Delay(100, CancellationToken);
		}
	}
#endif
#endif

	private static string NewKey() => $"test:{Guid.NewGuid()}";
}
#endif
