#if (cqrs)
namespace CleanSlices.Core.Domain;

// What queries read from: nothing loaded through it is tracked.
public interface IReadDb
{
	public IQueryable<T> Query<T>() where T : class;
}
#endif
