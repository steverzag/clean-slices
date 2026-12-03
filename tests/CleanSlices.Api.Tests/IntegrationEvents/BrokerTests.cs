#if (message_broker)
using System.Collections.Concurrent;
using System.Diagnostics;
#if (rabbitmq)
using System.Text;
#endif
using CleanSlices.Api.Tests.Infrastructure;
#if (servicebus)
using Azure.Messaging.ServiceBus;
#endif
using CleanSlices.Infrastructure.IntegrationEvents;
using CleanSlices.Infrastructure.IntegrationEvents.Broker;
#if (rabbitmq)
using CleanSlices.Infrastructure.IntegrationEvents.RabbitMq;
#endif
#if (!outbox)
using CleanSlices.Infrastructure.Persistence;
using CleanSlices.Infrastructure.Persistence.AfterCommit;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
#if (rabbitmq)
using RabbitMQ.Client;
#endif

namespace CleanSlices.Api.Tests.IntegrationEvents;

// Against the real broker (a container, or the Service Bus emulator); the test host's consumer runs the handlers,
// so tests wait for them.
public class BrokerTests(ApiFactory factory)
{
	private static readonly ConcurrentDictionary<string, bool> DeadLettered = [];
	private static readonly SemaphoreSlim DeadLetterReader = new(1, 1);

	private CancellationToken Ct => TestContext.Current.CancellationToken;

	private BrokerOptions Options => factory.Services.GetRequiredService<IOptions<BrokerOptions>>().Value;

	[Fact]
	public async Task An_event_sent_to_the_broker_reaches_its_handlers()
	{
		var testId = Guid.NewGuid();

		await SendAsync(new TestEvent(testId));

		Assert.Equal(1, await RecordingHandler.WaitForDeliveriesAsync(testId, 1, Ct));
	}

	[Fact]
	public async Task The_handlers_run_in_the_trace_that_sent_the_event()
	{
		using var source = new ActivitySource(nameof(BrokerTests));
		using var listener = new ActivityListener
		{
			ShouldListenTo = s => s == source,
			Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
		};
		ActivitySource.AddActivityListener(listener);
		var testId = Guid.NewGuid();

		ActivityTraceId sent;
		using (var activity = source.StartActivity("send")!)
		{
			sent = activity.TraceId;
			await SendAsync(new TestEvent(testId));
		}

		var handled = await HandledEvents.WaitForAsync(h => h.Event is TestEvent e && e.TestId == testId, Ct);
		Assert.Equal(sent, handled?.TraceId);
	}
#if (!outbox)

	[Fact]
	public async Task An_event_published_during_a_save_is_sent_once_the_save_commits()
	{
		var testId = Guid.NewGuid();
		await using var scope = factory.Services.CreateAsyncScope();

		// As inside a save, from a domain event handler: the save pipeline's first step marks it.
		scope.ServiceProvider.GetRequiredService<AfterCommitActions>().Start(scope.ServiceProvider.GetRequiredService<AppDbContext>());
		await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().Publish(new TestEvent(testId), Ct);
		await Task.Delay(500, Ct);
		Assert.Equal(0, RecordingHandler.DeliveriesOf(testId));

		await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);

		Assert.Equal(1, await RecordingHandler.WaitForDeliveriesAsync(testId, 1, Ct));
	}

	[Fact]
	public async Task An_event_published_outside_a_save_is_sent_at_once()
	{
		var testId = Guid.NewGuid();
		await using var scope = factory.Services.CreateAsyncScope();

		await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().Publish(new TestEvent(testId), Ct);

		Assert.Equal(1, await RecordingHandler.WaitForDeliveriesAsync(testId, 1, Ct));
	}
#endif

	[Fact]
	public async Task A_failing_handler_gets_every_delivery_then_the_message_goes_to_the_dead_letter_queue()
	{
		var testId = Guid.NewGuid();
		var messageId = await SendAsync(new TestEvent(testId, Fail: true));

		Assert.True(await IsDeadLetteredAsync(messageId), "The message never reached the dead-letter queue.");
#if (inbox)
		// The other handler succeeded on the first delivery; the inbox skipped it on the redeliveries.
		Assert.Equal(1, RecordingHandler.DeliveriesOf(testId));
#else
		// The other handler ran on every delivery: one failing handler doesn't stop the rest.
		Assert.Equal(Options.MaxDeliveries, RecordingHandler.DeliveriesOf(testId));
#endif
	}

	[Fact]
	public async Task A_message_that_cant_be_read_goes_to_the_dead_letter_queue_at_once()
	{
		var messageId = Guid.NewGuid().ToString();

		await SendRawAsync(messageId, "NoSuchEvent", "{}");

		Assert.True(await IsDeadLetteredAsync(messageId), "The message never reached the dead-letter queue.");
	}

	[Fact]
	public async Task A_message_whose_id_isnt_a_guid_goes_to_the_dead_letter_queue_at_once()
	{
		var messageId = $"not-a-guid-{Guid.NewGuid():N}";
		var (name, payload) = factory.Services.GetRequiredService<IntegrationEventSerializer>().Serialize(new TestEvent(Guid.NewGuid()));

		await SendRawAsync(messageId, name, payload);

		Assert.True(await IsDeadLetteredAsync(messageId), "The message never reached the dead-letter queue.");
	}

	private async Task<string> SendAsync(TestEvent testEvent)
	{
		var message = new IntegrationEventMessage(Guid.NewGuid(), testEvent);
		await factory.Services.GetRequiredService<IMessageDispatcher>().Dispatch(message, Ct);
		return message.Id.ToString();
	}

	// Tests share the dead-letter queue: whoever reads it records every message id it finds.
	private async Task<bool> IsDeadLetteredAsync(string messageId)
	{
		var deadline = DateTime.UtcNow.AddSeconds(30);
		while (!DeadLettered.ContainsKey(messageId) && DateTime.UtcNow < deadline)
		{
			await DeadLetterReader.WaitAsync(Ct);
			try
			{
				foreach (var id in await ReadDeadLettersAsync())
				{
					DeadLettered[id] = true;
				}
			}
			finally
			{
				DeadLetterReader.Release();
			}

			await Task.Delay(100, Ct);
		}

		return DeadLettered.ContainsKey(messageId);
	}
#if (rabbitmq)

	// Routed like a real event, whatever its name.
	private async Task SendRawAsync(string messageId, string name, string body)
	{
		var connection = factory.Services.GetRequiredService<IConnection>();
		await factory.Services.GetRequiredService<RabbitMqTopology>().EnsureAsync(connection, Ct);
		await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
		var properties = new BasicProperties { MessageId = messageId, Type = name, Persistent = true };
		await channel.BasicPublishAsync(Options.Topic, routingKey: nameof(TestEvent), mandatory: false, properties, Encoding.UTF8.GetBytes(body), Ct);
	}

	private async Task<List<string>> ReadDeadLettersAsync()
	{
		var ids = new List<string>();
		await using var channel = await factory.Services.GetRequiredService<IConnection>().CreateChannelAsync(cancellationToken: Ct);
		while (await channel.BasicGetAsync($"{Options.Subscription}.dead-letter", autoAck: true, Ct) is { } dead)
		{
			ids.Add(dead.BasicProperties.MessageId ?? string.Empty);
		}

		return ids;
	}
#elif (servicebus)

	private async Task SendRawAsync(string messageId, string name, string body)
	{
		await using var sender = factory.Services.GetRequiredService<ServiceBusClient>().CreateSender(Options.Topic);
		await sender.SendMessageAsync(new ServiceBusMessage(body) { MessageId = messageId, Subject = name }, Ct);
	}

	private async Task<List<string>> ReadDeadLettersAsync()
	{
		await using var receiver = factory.Services.GetRequiredService<ServiceBusClient>().CreateReceiver(Options.Topic, Options.Subscription,
			new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete });
		var dead = await receiver.ReceiveMessagesAsync(maxMessages: 100, maxWaitTime: TimeSpan.FromSeconds(1), Ct);
		return [.. dead.Select(m => m.MessageId)];
	}
#endif
}
#endif
