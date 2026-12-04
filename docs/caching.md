# Caching

Endpoints cache through **`HybridCache`** (`Microsoft.Extensions.Caching.Hybrid`): a copy in the memory of each instance, and a second level behind it when one is configured. One call reads the cached value or creates it, and only one request creates it when many ask at once.

Nothing is cached by default. Caching is a decision per endpoint: add it where reads are frequent and a slightly old answer is acceptable.

<!--#if (fusioncache_redis)-->
**In this solution:** [FusionCache](https://github.com/ZiggyCreatures/FusionCache) runs `HybridCache`, with Redis as its second level and as its **backplane**: when one instance changes or removes a value, the others drop their copy in memory.
<!--#elseif (fusioncache)-->
**In this solution:** [FusionCache](https://github.com/ZiggyCreatures/FusionCache) runs `HybridCache`, in memory. With the Redis option it also gets Redis as its second level and backplane.
<!--#else-->
**In this solution:** Microsoft's `HybridCache`, with Redis as its second level (`IDistributedCache`), shared by every instance.
<!--#endif-->

## Caching a read

The key is built in one place, next to `UserCache` in `Infrastructure/Caching/`, so the read and the removal can't drift apart:

```csharp
public static class ProductCache
{
	public static string Key(Guid id) => $"product:{id}";
}
```

```csharp
public async Task<IResult> Handler(AppDbContext context, HybridCache cache, Guid id, CancellationToken cancellationToken)
{
	var product = await cache.GetOrCreateAsync<GetProductByIdResponse?>(
		ProductCache.Key(id),
		async token => await context.Set<Product>()
			.AsNoTracking()
			.Where(p => p.Id == id)
			.Select(p => new GetProductByIdResponse(p.Id, p.Name, p.CreatedAt))
			.FirstOrDefaultAsync(token),
		cancellationToken: cancellationToken);

	return product is null ? throw ProductErrors.NotFound(id) : Results.Ok(product);
}
```

- **Cache responses, not entities**: an entity carries change tracking and navigation properties. Make the response an immutable `record`: depending on the implementation, every caller can get the **same instance** from memory, so a caller that changed it would change it for everyone.
- **Keys name what they hold**: `product:{id}`. Keys for data that depends on the user must contain the user ID. Keep one type per key prefix: reading a key as another type than it was stored with throws.
- Entries expire after **5 minutes** unless you pass `HybridCacheEntryOptions` with another expiration.
<!--#if (redis && !fusioncache)-->
  The copy in each instance's memory expires after **1 minute** (`LocalCacheExpiration`, set in `Infrastructure/Caching/CachingRegistration.cs`), so another instance's change shows within a minute; see [Several instances](#several-instances).
<!--#endif-->
- **Tags** remove groups of entries at once: cache a list with `tags: ["products"]`, then `RemoveByTagAsync("products")` when any product changes.
<!--#if (!fusioncache_redis)-->
  With several instances, a removal by tag doesn't reach the other instances' memory: see [Several instances](#several-instances).
<!--#endif-->

## Removing a value when the data changes

1. The entity raises an event in each method that changes it. `cleanslices add feature` generates the created and deleted events only: add `public sealed record ProductUpdatedDomainEvent(Guid Id) : IDomainEvent;` to `ProductDomainEvents.cs`, and call `Raise(new ProductUpdatedDomainEvent(Id));` in `Product.UpdateName`, once the name has changed.

2. A **domain event handler** removes the cached copy, **after the commit** with `IAfterCommit`:

   ```csharp
   internal sealed class ForgetCachedProductHandler(HybridCache cache, IAfterCommit afterCommit)
   	: INotificationHandler<ProductUpdatedDomainEvent>, INotificationHandler<ProductDeletedDomainEvent>
   {
   	public Task Handle(ProductUpdatedDomainEvent notification, CancellationToken cancellationToken) => Forget(notification.Id);

   	public Task Handle(ProductDeletedDomainEvent notification, CancellationToken cancellationToken) => Forget(notification.Id);

   	private Task Forget(Guid id)
   	{
   		afterCommit.Enqueue(ct => cache.RemoveAsync(ProductCache.Key(id), ct).AsTask());
   		return Task.CompletedTask;
   	}
   }
   ```

Domain event handlers run before the commit. Removing the value there would leave a gap: a request reading before the commit could cache the old values again. `IAfterCommit` (`Infrastructure/Persistence/AfterCommit/`) queues the work during the save, runs it once the data is committed, and drops it if the save fails. A failing action is logged; the data is already saved. Inside a transaction you open yourself, the actions wait for your `CommitAsync`, and are dropped if the transaction rolls back or ends without a commit.

<!--#if (samples)-->
The entity raises the event in each method that changes it. In the sample features, `User` raises `UserUpdatedDomainEvent` and `ForgetCachedUserHandler` removes the cached user, read by `GetUserById`.
<!--#endif-->

<!--#if (redis)-->
## Redis

- The AppHost runs Redis in a container (`AddRedis("cache")`); the API gets its connection string as `ConnectionStrings:cache`. Point it at an existing server by setting that connection string.
<!--#if (idempotency)-->
- `IDistributedCache` is Redis, so everything that uses it shares it across instances: idempotency keys too, and `HybridCache`'s second level.
<!--#else-->
- `IDistributedCache` is Redis, so everything that uses it shares it across instances, `HybridCache`'s second level included.
<!--#endif-->
- Keys are prefixed with the application name (`InstanceName` in `Infrastructure/Caching/CachingRegistration.cs`), so other applications on the same server don't read or overwrite them.
- The AppHost and the tests run the same Redis version (`7.4`); change both together.
<!--#if (fusioncache_redis)-->
- **When Redis is down**, the cache keeps working from memory and the database: after the first error, FusionCache skips Redis for 30 seconds (circuit breaker) instead of waiting for it on every call, a Redis call never waits more than a second, and writes and removals reach Redis in the background. When Redis is back, FusionCache sends the changes it missed (auto-recovery).
<!--#else-->
- **When Redis is down**, the cache keeps working from memory and the database. The connection fails fast (`FailFastWhenRedisIsDown` in `CachingRegistration.cs`): while it's disconnected, a Redis call fails at once instead of waiting for it to come back, and no call waits more than a second. A read that misses memory goes to the database; a removal after the commit is logged and the value stays in Redis until it expires (see [Trade-offs](#trade-offs)). Without these settings, a read waited up to 14 seconds and every change about 6.
<!--#endif-->
<!--#if (idempotency || signalr_redis)-->
- Redis is in the readiness check (`/health`): idempotency keys or SignalR need it too, so an instance without Redis isn't ready.
<!--#else-->
<!--#if (fusioncache_redis)-->
- Redis isn't in the readiness check (`/health`): only the cache uses it, and the cache works without it, so a Redis outage doesn't take every instance out of service. Watch for it in the logs (FusionCache's warnings) and in the cache metrics. If you add something that needs Redis, remove `DisableHealthChecks` in `CachingRegistration.cs`.
<!--#else-->
- Redis isn't in the readiness check (`/health`): only the cache uses it, and the cache works without it, so a Redis outage doesn't take every instance out of service. Watch for it in the logs (the Redis client's connection errors). If you add something that needs Redis, remove `DisableHealthChecks` in `CachingRegistration.cs`.
<!--#endif-->
<!--#endif-->
- **License**: Redis 7.4 and later are source-available (RSALv2 / SSPLv1), and Redis 8 adds AGPLv3. The container is fine for development; check the terms before using it in production. [Valkey](https://valkey.io) and [Garnet](https://github.com/microsoft/garnet) speak the same protocol and are open source: only the AppHost line and its hosting package change (`AddValkey("cache")` from `Aspire.Hosting.Valkey`, `AddGarnet("cache")` from `Aspire.Hosting.Garnet`, instead of `Aspire.Hosting.Redis`).
<!--#endif-->

## Several instances

<!--#if (fusioncache_redis)-->
FusionCache's backplane keeps the instances in step: removing or changing a value on one instance tells the others, through Redis, to drop their copy in memory. A test checks it with two instances (`Caching/HybridCacheTests.cs`).
<!--#elseif (redis)-->
Microsoft's `HybridCache` has **no backplane**: removing a value on one instance removes it from Redis and from that instance's memory, but the other instances keep their copy in memory until it expires: **1 minute** here (`LocalCacheExpiration` in `CachingRegistration.cs`; 5 minutes is the library's default). **Tags are the same**: `RemoveByTagAsync` clears the tagged entries for this instance and Redis, not the other instances' memory. Tests show both with two instances (`Caching/HybridCacheTests.cs`). If a minute is too long, shorten `LocalCacheExpiration`, or add the FusionCache option, which brings a backplane with Redis.
<!--#else-->
Each instance has its own memory: removing a value on one instance doesn't remove it from the others. With several instances, add the Redis option, which gives FusionCache a shared second level and a backplane.
<!--#endif-->
<!--#if (fusioncache)-->

## FusionCache

FusionCache (MIT) is registered as `HybridCache` (`AsHybridCache()`), so code only uses `HybridCache`. It's maintained mainly by one author and widely used.

Its defaults are set in `Infrastructure/Caching/CachingRegistration.cs`, and apply to every call:

| Setting | Value | Effect |
|---|---|---|
| `Duration` | 5 minutes | How long a value is fresh. `HybridCacheEntryOptions.Expiration` overrides it per call. |
| **Fail-safe** (`IsFailSafeEnabled`) | on, for up to 2 hours | When refreshing an expired value fails, the last good value is served instead of the error, and refreshing is retried after 30 seconds (`FailSafeThrottleDuration`). |
| `FactorySoftTimeout` | 1 second | When refreshing takes longer and there's a last good value, that value is served, and the refresh finishes in the background. With nothing to fall back on, the call waits for the factory. |

Not on by default, one line each in `WithDefaultEntryOptions`: **eager refresh** (`EagerRefreshThreshold = 0.9f` refreshes in the background when a value is read late in its life), **jitter** (`JitterMaxDuration`, so many instances don't refresh at the same moment), and a **hard timeout** (`FactoryHardTimeout`: the call fails instead of waiting for a slow factory, even with nothing to fall back on).

These can only be set here, for every call: `HybridCacheEntryOptions` has expirations and flags only. Setting them per call means injecting FusionCache's own interface, `IFusionCache`, which ties that code to FusionCache.

- **Memory**: with fail-safe, a value stays stored for up to 2 hours after it stops being fresh (in memory, and in Redis when there is one), so it can be served if refreshing fails.
- **Logs**: FusionCache logs each call at `Information`; `appsettings.json` keeps only its warnings (`"ZiggyCreatures.Caching.Fusion": "Warning"`), such as a failing factory or fail-safe being used.
- **Metrics and traces**: `AddFusionCacheInstrumentation()` sends hits, misses and fail-safe activations to OpenTelemetry, shown in the Aspire dashboard.
<!--#endif-->

## Trade-offs

<!--#if (fusioncache_redis)-->
- A cached answer can be old: by up to its expiration if a change is missed, for example data changed outside the application, or a backplane message lost while an instance was disconnected.
<!--#else-->
- A cached answer can be old: by up to its expiration if a change is missed, for example data changed outside the application, or a removal on another instance.
<!--#endif-->
- Removing after the commit narrows the gap, but a read that started before the commit and finishes after the removal can still store the old values. Short expirations bound how long that lasts.
<!--#if (redis && !fusioncache)-->
- When removing a value from Redis fails after the commit (Redis down or a network error), the error is logged and the old value stays in Redis until it expires, for **every** instance, not just this one.
<!--#endif-->
<!--#if (fusioncache)-->
- Fail-safe serves an old value when refreshing fails, for up to 2 hours: the API keeps answering when the database is down, with data that can be that old. Shorten `FailSafeMaxDuration`, or turn fail-safe off per entry through `IFusionCache`, for data that must not be served old.
<!--#endif-->
- "Not found" is cached too (a `null` value): fine for IDs that never come back, worth a shorter expiration for lookups by name.
