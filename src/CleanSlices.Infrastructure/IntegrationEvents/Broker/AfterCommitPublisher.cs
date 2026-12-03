#if (message_broker && !outbox)
using CleanSlices.Infrastructure.Persistence.AfterCommit;
using Microsoft.Extensions.Options;

namespace CleanSlices.Infrastructure.IntegrationEvents.Broker;

internal sealed class AfterCommitPublisher(IAfterCommit afterCommit, IMessageDispatcher dispatcher, IOptions<BrokerOptions> options) : IIntegrationEventPublisher
{
	public Task Publish(IIntegrationEvent integrationEvent, CancellationToken ct = default)
	{
		var message = new IntegrationEventMessage(Guid.CreateVersion7(), integrationEvent);
		if (afterCommit.IsSaving)
		{
			afterCommit.Enqueue(token => DispatchAfterCommit(message, token));
			return Task.CompletedTask;
		}

		return dispatcher.Dispatch(message, ct);
	}

	// A broker that blocks publishers (low memory or disk) would otherwise hold the request, and a client that
	// ignores cancellation while it connects (Service Bus, to a host that doesn't answer) as well: stop waiting.
	private async Task DispatchAfterCommit(IntegrationEventMessage message, CancellationToken ct)
	{
		var timeout = options.Value.PublishTimeout;
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
		var sending = dispatcher.Dispatch(message, limit.Token);
		try
		{
			await sending.WaitAsync(timeout, ct);
		}
		catch (TimeoutException ex)
		{
			await limit.CancelAsync();
			_ = sending.ContinueWith(static t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
			throw new TimeoutException($"The broker didn't take integration event {message.Id} within {timeout.TotalSeconds:0.#} s.", ex);
		}
	}
}
#endif
