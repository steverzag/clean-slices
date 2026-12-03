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

	// A broker that blocks publishers (low memory or disk) would otherwise hold the request forever.
	private async Task DispatchAfterCommit(IntegrationEventMessage message, CancellationToken ct)
	{
		var timeout = options.Value.PublishTimeout;
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
		limit.CancelAfter(timeout);
		try
		{
			await dispatcher.Dispatch(message, limit.Token);
		}
		catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
		{
			throw new TimeoutException($"The broker didn't take integration event {message.Id} within {timeout.TotalSeconds:0.#} s.", ex);
		}
	}
}
#endif
