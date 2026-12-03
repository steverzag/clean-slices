#if (cache || hybrid_cache)
#if (redis)
using Microsoft.Extensions.Caching.StackExchangeRedis;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#if (fusioncache_redis)
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
#endif
#if (fusioncache)
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
#endif
#if (fusioncache_redis)
using StackExchange.Redis;
#endif
#if (fusioncache)
using ZiggyCreatures.Caching.Fusion;
#endif
#if (fusioncache_redis)
using ZiggyCreatures.Caching.Fusion.Backplane.StackExchangeRedis;
using ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson;
#endif

namespace CleanSlices.Infrastructure.Caching;

internal static class CachingRegistration
{
	extension(IHostApplicationBuilder builder)
	{
		public IHostApplicationBuilder AddCaching()
		{
			var services = builder.Services;

#if (fusioncache_redis && !idempotency && !signalr_redis)
			builder.AddRedisDistributedCache(InfrastructureRegistration.CacheConnectionName, settings => settings.DisableHealthChecks = true);
#elif (redis)
			builder.AddRedisDistributedCache(InfrastructureRegistration.CacheConnectionName);
#elif (cache)
			services.AddDistributedMemoryCache();
#endif
#if (redis)
			services.Configure<RedisCacheOptions>(options => options.InstanceName = $"{builder.Environment.ApplicationName}:");
#endif
#if (fusioncache)
			services.AddFusionCache()
#if (fusioncache_redis)
				.WithOptions(options =>
				{
					options.BackplaneChannelPrefix = builder.Environment.ApplicationName;
					options.DistributedCacheCircuitBreakerDuration = TimeSpan.FromSeconds(30);
					options.BackplaneCircuitBreakerDuration = TimeSpan.FromSeconds(30);
				})
#endif
				.WithDefaultEntryOptions(new FusionCacheEntryOptions
				{
					Duration = TimeSpan.FromMinutes(5),
					IsFailSafeEnabled = true,
					FailSafeMaxDuration = TimeSpan.FromHours(2),
					FailSafeThrottleDuration = TimeSpan.FromSeconds(30),
					FactorySoftTimeout = TimeSpan.FromSeconds(1),
#if (fusioncache_redis)
					DistributedCacheHardTimeout = TimeSpan.FromSeconds(1),
					AllowBackgroundDistributedCacheOperations = true,
#endif
				})
#if (fusioncache_redis)
				.WithRegisteredDistributedCache()
				.WithSerializer(new FusionCacheSystemTextJsonSerializer())
				.WithBackplane(sp => new RedisBackplane(
					Options.Create(new RedisBackplaneOptions
					{
						ConnectionMultiplexerFactory = () => Task.FromResult(sp.GetRequiredService<IConnectionMultiplexer>()),
					}),
					sp.GetRequiredService<ILogger<RedisBackplane>>()))
#endif
				.AsHybridCache();

			services.AddOpenTelemetry()
				.WithTracing(tracing => tracing.AddFusionCacheInstrumentation())
				.WithMetrics(metrics => metrics.AddFusionCacheInstrumentation());
#elif (hybrid_cache)
			services.AddHybridCache();
#endif

			return builder;
		}
	}
}
#endif
