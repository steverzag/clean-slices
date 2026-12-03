#if (hybrid_cache)
namespace CleanSlices.Infrastructure.Caching;

public static class UserCache
{
	public static string Key(Guid id) => $"user:{id}";
}
#endif
