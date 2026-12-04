#if (hybrid_cache)
using CleanSlices.Api.Tests.Infrastructure;
#if (redis)
using CleanSlices.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Distributed;
#endif
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
#if (redis)
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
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

	[Fact]
	public async Task Keys_in_Redis_start_with_the_application_name()
	{
		var cache = factory.Services.GetRequiredService<HybridCache>();
		var prefix = $"{factory.Services.GetRequiredService<IHostEnvironment>().ApplicationName}:";
		var key = NewKey();

		await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult("stored"), cancellationToken: CancellationToken);

		Assert.StartsWith(prefix, await WaitUntilInRedisAsync(key));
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
#if (fusioncache)
		await cache.RemoveAsync(key, CancellationToken);
#else
		// Microsoft's HybridCache passes the error on; removals after the commit log it.
		await Assert.ThrowsAsync<RedisConnectionException>(() => cache.RemoveAsync(key, CancellationToken).AsTask());
#endif
		watch.Stop();

		Assert.Equal("from the database", value);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Took {watch.Elapsed}.");
#if (!idempotency && !signalr_redis)

		// Only the cache uses Redis, so the instance stays ready.
		using var response = await instance.CreateClient().GetAsync("/health", CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
#endif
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
#else

	[Fact]
	public async Task A_value_removed_on_one_instance_stays_on_the_others_until_it_expires()
	{
		// Microsoft's HybridCache has no backplane: the other instances keep their copy in memory.
		// The FusionCache option with Redis adds one; see docs/caching.md.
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

	[Fact]
	public async Task Removing_a_tag_on_one_instance_leaves_the_others_copy_until_it_expires()
	{
		await using var other = factory.AnotherInstance();
		var first = factory.Services.GetRequiredService<HybridCache>();
		var second = other.Services.GetRequiredService<HybridCache>();
		var key = NewKey();
		string[] tags = [NewKey()];

		await first.GetOrCreateAsync(key, _ => ValueTask.FromResult("old"), tags: tags, cancellationToken: CancellationToken);
		await WaitUntilInRedisAsync(key);
		await second.RemoveByTagAsync(tags[0], CancellationToken);

		Assert.Equal("new", await second.GetOrCreateAsync(key, _ => ValueTask.FromResult("new"), tags: tags, cancellationToken: CancellationToken));
		Assert.Equal("old", await first.GetOrCreateAsync(key, _ => ValueTask.FromResult("new"), tags: tags, cancellationToken: CancellationToken));
	}
#endif

	// The second level can be written after GetOrCreateAsync returns: wait for it, or a late write
	// could put the old value back after a removal. Returns the key as stored in Redis.
	private async Task<string> WaitUntilInRedisAsync(string key)
	{
		var server = factory.Services.GetRequiredService<IConnectionMultiplexer>().GetServers()[0];
		var deadline = DateTime.UtcNow.AddSeconds(5);
		while (true)
		{
			await foreach (var stored in server.KeysAsync(pattern: $"*{key}"))
			{
				return stored.ToString();
			}

			Assert.True(DateTime.UtcNow < deadline, $"'{key}' never reached Redis.");
			await Task.Delay(50, CancellationToken);
		}
	}
#endif

	private static string NewKey() => $"test:{Guid.NewGuid()}";
}
#endif
