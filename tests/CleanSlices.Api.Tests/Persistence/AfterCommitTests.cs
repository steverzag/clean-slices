#if (after_commit)
using CleanSlices.Api.Tests.Infrastructure;
using CleanSlices.Infrastructure.Persistence;
using CleanSlices.Infrastructure.Persistence.AfterCommit;
using CleanSlices.Infrastructure.Persistence.SaveChanges;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CleanSlices.Api.Tests.Persistence;

public class AfterCommitTests
{
	private readonly AfterCommitActions _actions = new();
	private readonly List<string> _ran = [];

	private AfterCommitStep Step => new(_actions, NullLogger<AfterCommitStep>.Instance);

	[Fact]
	public async Task Queued_actions_run_after_the_commit_in_order()
	{
		Enqueue("first");
		Enqueue("second");
		Assert.Empty(_ran);

		await Step.AfterCommitAsync(null!, TestContext.Current.CancellationToken);

		Assert.Equal(["first", "second"], _ran);
	}

	[Fact]
	public async Task Queued_actions_are_dropped_when_the_save_fails()
	{
		Enqueue("dropped");

		await Step.SaveFailedAsync(null!, TestContext.Current.CancellationToken);
		await Step.AfterCommitAsync(null!, TestContext.Current.CancellationToken);

		Assert.Empty(_ran);
	}

	[Fact]
	public async Task A_failing_action_doesnt_stop_the_others()
	{
		_actions.Enqueue(_ => throw new InvalidOperationException("Cache unavailable"));
		Enqueue("after the failure");

		await Step.AfterCommitAsync(null!, TestContext.Current.CancellationToken);

		Assert.Equal(["after the failure"], _ran);
	}

	[Fact]
	public async Task Actions_run_once_even_when_the_context_saves_again()
	{
		Enqueue("once");

		await Step.AfterCommitAsync(null!, TestContext.Current.CancellationToken);
		await Step.AfterCommitAsync(null!, TestContext.Current.CancellationToken);

		Assert.Equal(["once"], _ran);
	}

	[Fact]
	public async Task Actions_still_run_when_the_request_was_cancelled_after_its_commit()
	{
		_actions.Enqueue(token =>
		{
			token.ThrowIfCancellationRequested();
			_ran.Add("sent");
			return Task.CompletedTask;
		});

		await Step.AfterCommitAsync(null!, new CancellationToken(canceled: true));

		Assert.Equal(["sent"], _ran);
	}

	private void Enqueue(string name) => _actions.Enqueue(_ =>
	{
		_ran.Add(name);
		return Task.CompletedTask;
	});
}

public class AfterCommitPipelineTests(ApiFactory factory)
{
	private bool _ran;

	private static CancellationToken Ct => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_save_is_in_progress_from_the_first_step_until_it_ends()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var actions = scope.ServiceProvider.GetRequiredService<AfterCommitActions>();
		var step = new SaveInProgressStep(actions);
		Assert.False(actions.IsSaving);

		await step.BeforeSaveAsync(context, Ct);
		Assert.True(actions.IsSaving);
		await step.AfterCommitAsync(context, Ct);
		Assert.False(actions.IsSaving);

		await step.BeforeSaveAsync(context, Ct);
		await step.SaveFailedAsync(context, Ct);
		Assert.False(actions.IsSaving);
		Assert.Equal(int.MinValue, step.Order);
	}

	[Fact]
	public async Task A_transaction_that_ends_without_a_commit_ends_the_save()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = Start(scope);
		var afterCommit = scope.ServiceProvider.GetRequiredService<IAfterCommit>();

		await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			await using var transaction = await context.Database.BeginTransactionAsync(Ct);
			await context.SaveChangesAsync(Ct);
			Assert.True(afterCommit.IsSaving);
		});

		Assert.False(afterCommit.IsSaving);
		await context.SaveChangesAsync(Ct);
		Assert.False(_ran);
	}

	[Fact]
	public async Task A_synchronous_rollback_ends_the_save()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = Start(scope);
		var afterCommit = scope.ServiceProvider.GetRequiredService<IAfterCommit>();

		await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			await using var transaction = await context.Database.BeginTransactionAsync(Ct);
			await context.SaveChangesAsync(Ct);
			transaction.Rollback();
		});

		Assert.False(afterCommit.IsSaving);
		await context.SaveChangesAsync(Ct);
		Assert.False(_ran);
	}

	[Fact]
	public async Task Inside_a_transaction_queued_actions_wait_for_its_commit()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = Start(scope);

		await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			await using var transaction = await context.Database.BeginTransactionAsync(Ct);
			await context.SaveChangesAsync(Ct);
			Assert.False(_ran);
			await transaction.CommitAsync(Ct);
		});

		Assert.True(_ran);
	}

	[Fact]
	public async Task Queued_actions_are_dropped_when_the_transaction_rolls_back()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = Start(scope);

		await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			await using var transaction = await context.Database.BeginTransactionAsync(Ct);
			await context.SaveChangesAsync(Ct);
			await transaction.RollbackAsync(Ct);
		});
		await context.SaveChangesAsync(Ct);

		Assert.False(_ran);
	}

	[Fact]
	public async Task Queued_actions_are_dropped_when_the_transaction_ends_without_a_commit()
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var context = Start(scope);

		await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			await using var transaction = await context.Database.BeginTransactionAsync(Ct);
			await context.SaveChangesAsync(Ct);
		});
		await context.SaveChangesAsync(Ct);

		Assert.False(_ran);
	}

	[Fact]
	public async Task A_step_that_fails_before_the_save_ends_the_save_and_drops_queued_actions()
	{
		await using var host = factory.WithWebHostBuilder(builder =>
			builder.ConfigureTestServices(services => services.AddScoped<ISaveChangesStep, FailingOnceStep>()));
		await using var scope = host.Services.CreateAsyncScope();
		var context = Start(scope);

		await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync(Ct));
		Assert.False(scope.ServiceProvider.GetRequiredService<IAfterCommit>().IsSaving);
		await context.SaveChangesAsync(Ct);

		Assert.False(_ran);
	}

	private AppDbContext Start(AsyncServiceScope scope)
	{
		scope.ServiceProvider.GetRequiredService<IAfterCommit>().Enqueue(_ =>
		{
			_ran = true;
			return Task.CompletedTask;
		});

		return scope.ServiceProvider.GetRequiredService<AppDbContext>();
	}

	private sealed class FailingOnceStep : ISaveChangesStep
	{
		private bool _failed;

		public int Order => 1;

		public ValueTask BeforeSaveAsync(DbContext context, CancellationToken cancellationToken)
		{
			if (_failed)
			{
				return ValueTask.CompletedTask;
			}

			_failed = true;
			throw new InvalidOperationException("Failing on purpose before the save.");
		}
	}
}
#endif
