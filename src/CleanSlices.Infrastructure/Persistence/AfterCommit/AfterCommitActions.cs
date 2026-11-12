#if (after_commit)
using Microsoft.EntityFrameworkCore;

namespace CleanSlices.Infrastructure.Persistence.AfterCommit;

internal sealed class AfterCommitActions : IAfterCommit
{
	private readonly List<Func<CancellationToken, Task>> _queued = [];
	private DbContext? _saving;
	private Guid? _transactionId;

	public bool IsSaving
	{
		get
		{
			// A transaction that was disposed or rolled back synchronously ends the save without anyone being told.
			if (_saving is { } context && _transactionId is { } id && context.Database.CurrentTransaction?.TransactionId != id)
			{
				End();
				_queued.Clear();
			}

			return _saving is not null;
		}
	}

	public void Start(DbContext context)
	{
		_saving = context;
		_transactionId = context.Database.CurrentTransaction?.TransactionId;
	}

	public void End()
	{
		_saving = null;
		_transactionId = null;
	}

	public void Enqueue(Func<CancellationToken, Task> action)
	{
		ArgumentNullException.ThrowIfNull(action);
		_queued.Add(action);
	}

	public IReadOnlyList<Func<CancellationToken, Task>> TakeAll()
	{
		var taken = _queued.ToList();
		_queued.Clear();
		return taken;
	}
}
#endif
