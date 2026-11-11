using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CleanSlices.Infrastructure.Persistence.SaveChanges;

internal sealed class SaveChangesPipeline(IEnumerable<ISaveChangesStep> steps) : SaveChangesInterceptor, IDbTransactionInterceptor
{
	private readonly IReadOnlyList<ISaveChangesStep> _steps = [.. steps.OrderBy(step => step.Order)];
	private bool _running;

	// A save inside the caller's transaction isn't committed yet: the steps hear about it when that transaction ends.
	private Guid? _awaitingCommitOf;

	public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
		DbContextEventData eventData,
		InterceptionResult<int> result,
		CancellationToken cancellationToken = default)
	{
		var context = eventData.Context;
		if (context is null)
		{
			return result;
		}

		if (_running)
		{
			throw new InvalidOperationException(
				"SaveChanges was called while the save pipeline was running, which is not allowed. " +
				"Domain event handlers or any other flow should not call SaveChanges until the pipeline has completed.");
		}

		// The transaction of an earlier save ended without a commit: disposed, or rolled back synchronously.
		if (_awaitingCommitOf is { } transactionId && context.Database.CurrentTransaction?.TransactionId != transactionId)
		{
			await EndAsync(context, committed: false, cancellationToken);
		}

		_running = true;
		try
		{
			foreach (var step in _steps)
			{
				await step.BeforeSaveAsync(context, cancellationToken);
			}

			// Steps and handlers may have changed properties of tracked entities.
			context.ChangeTracker.DetectChanges();
		}
		catch
		{
			await EndAsync(context, committed: false, cancellationToken);
			throw;
		}
		finally
		{
			_running = false;
		}

		return result;
	}

	public override async ValueTask<int> SavedChangesAsync(
		SaveChangesCompletedEventData eventData,
		int result,
		CancellationToken cancellationToken = default)
	{
		if (eventData.Context is { } context)
		{
			if (context.Database.CurrentTransaction is { } transaction)
			{
				_awaitingCommitOf = transaction.TransactionId;
			}
			else
			{
				await EndAsync(context, committed: true, cancellationToken);
			}
		}

		return result;
	}

	public override async Task SaveChangesFailedAsync(
		DbContextErrorEventData eventData,
		CancellationToken cancellationToken = default)
	{
		if (eventData.Context is { } context)
		{
			await EndAsync(context, committed: false, cancellationToken);
		}
	}

	public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
		throw new NotSupportedException(
			$"The save pipeline runs asynchronous steps, which can't run inside a synchronous save. " +
			$"Use {nameof(DbContext.SaveChangesAsync)}.");

	public async Task TransactionCommittedAsync(
		DbTransaction transaction,
		TransactionEndEventData eventData,
		CancellationToken cancellationToken = default)
	{
		if (eventData.Context is { } context && eventData.TransactionId == _awaitingCommitOf)
		{
			await EndAsync(context, committed: true, cancellationToken);
		}
	}

	public async Task TransactionRolledBackAsync(
		DbTransaction transaction,
		TransactionEndEventData eventData,
		CancellationToken cancellationToken = default)
	{
		if (eventData.Context is { } context && eventData.TransactionId == _awaitingCommitOf)
		{
			await EndAsync(context, committed: false, cancellationToken);
		}
	}

	public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
		eventData.TransactionId == _awaitingCommitOf
			? throw new NotSupportedException(
				"The save pipeline runs asynchronous steps after the commit, which can't run inside a synchronous commit. Use CommitAsync.")
			: result;

	private async ValueTask EndAsync(DbContext context, bool committed, CancellationToken cancellationToken)
	{
		_awaitingCommitOf = null;
		foreach (var step in _steps)
		{
			await (committed ? step.AfterCommitAsync(context, cancellationToken) : step.SaveFailedAsync(context, cancellationToken));
		}
	}
}
