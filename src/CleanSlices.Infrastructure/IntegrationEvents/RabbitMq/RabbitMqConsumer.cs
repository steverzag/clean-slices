#if (rabbitmq)
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CleanSlices.Infrastructure.IntegrationEvents.Broker;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace CleanSlices.Infrastructure.IntegrationEvents.RabbitMq;

// Receives this app's queue and runs the handlers. Acknowledged once they all succeed; otherwise returned to
// the queue and delivered again, until the queue's delivery limit sends it to the dead-letter queue.
// While RabbitMQ can't be reached it tries again, and the API keeps running: the health check reports it.
internal sealed class RabbitMqConsumer(
	IConnectionFactory connections,
	RabbitMqTopology topology,
	IntegrationEventSerializer serializer,
	IntegrationEventHandlers handlers,
	IOptions<BrokerOptions> options,
	IHostEnvironment environment,
	ILogger<RabbitMqConsumer> logger) : BackgroundService
{
	private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
	private static readonly TimeSpan LastRetry = TimeSpan.FromSeconds(30);

	// The app's own source name is already traced by ServiceDefaults.
	private readonly ActivitySource _activities = new(environment.ApplicationName);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var retry = FirstRetry;
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await ConsumeAsync(() => retry = FirstRetry, stoppingToken);
			}
			catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == Constants.PreconditionFailed)
			{
				throw new InvalidOperationException(
					$"Queue '{topology.Queue}' already exists with other arguments ({ex.ShutdownReason.ReplyText}). " +
					"Messaging:MaxDeliveries only applies when the queue is created: delete the queue, or change its limit with a RabbitMQ policy.", ex);
			}
			catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
			{
				logger.LogWarning(ex, "Can't receive from RabbitMQ queue {Queue}; trying again in {Retry}", topology.Queue, retry);
			}

			try
			{
				await Task.Delay(retry, stoppingToken);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, LastRetry.Ticks));
		}
	}

	// Returns when the channel or the connection closes; the caller opens new ones.
	private async Task ConsumeAsync(Action receiving, CancellationToken stoppingToken)
	{
		// Not the publishing connection: RabbitMQ blocks a connection that publishes while memory or disk is low,
		// and acknowledgements on it would wait as well.
		await using var connection = await connections.CreateConnectionAsync($"{environment.ApplicationName} consumer", stoppingToken);
		await topology.EnsureAsync(connection, stoppingToken);

		await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
		await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: options.Value.Prefetch, global: false, stoppingToken);

		var closed = new TaskCompletionSource<ShutdownEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
		channel.ChannelShutdownAsync += (_, reason) =>
		{
			closed.TrySetResult(reason);
			return Task.CompletedTask;
		};

		var consumer = new AsyncEventingBasicConsumer(channel);
		consumer.ReceivedAsync += (_, delivery) => ReceiveAsync(channel, delivery, stoppingToken);
		var consumerTag = await channel.BasicConsumeAsync(topology.Queue, autoAck: false, consumer, stoppingToken);
		receiving();

		try
		{
			var reason = await closed.Task.WaitAsync(stoppingToken);
			logger.LogWarning("RabbitMQ closed the channel of queue {Queue}: {Reason}", topology.Queue, reason.ReplyText);
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
			// Stop taking messages; those already taken and not acknowledged go back to the queue.
			await channel.BasicCancelAsync(consumerTag, noWait: false, CancellationToken.None);
		}
	}

	private async Task ReceiveAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken ct)
	{
		var properties = delivery.BasicProperties;
		var name = properties.Type ?? string.Empty;
		using var activity = StartActivity(name, properties);
		activity?.SetTag("messaging.message.id", properties.MessageId);

		IntegrationEventMessage message;
		try
		{
			var integrationEvent = serializer.Deserialize(name, Encoding.UTF8.GetString(delivery.Body.Span));
			message = new IntegrationEventMessage(Guid.Parse(properties.MessageId ?? string.Empty), integrationEvent);
		}
		catch (Exception ex) when (ex is UnknownIntegrationEventException or JsonException or FormatException)
		{
			// Delivering it again can't fix a message that can't be read.
			activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
			logger.LogError(ex, "Integration event {Name} {Id} can't be read; it goes to the dead-letter queue", name, properties.MessageId);
			await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, CancellationToken.None);
			return;
		}

		try
		{
			await handlers.RunAsync(message, ct);
		}
		catch (Exception ex) when (!ct.IsCancellationRequested)
		{
			activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
			logger.LogWarning(ex, "Integration event {Name} {Id} failed; RabbitMQ delivers it again until its delivery limit", name, message.Id);
			await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
			return;
		}

		// Not with the stopping token: handlers that finished while the app stops are still acknowledged.
		await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
	}

	// Inside RabbitMQ.Client's delivery span when it's traced; otherwise continues the publisher's trace itself.
	private Activity? StartActivity(string name, IReadOnlyBasicProperties properties)
	{
		if (Activity.Current is not null)
		{
			return _activities.StartActivity($"handle {name}");
		}

		var traceParent = properties.Headers is { } headers
			&& headers.TryGetValue(BrokerMessage.TraceParentHeader, out var header) && header is byte[] bytes
			? Encoding.UTF8.GetString(bytes)
			: null;
		return _activities.StartActivity($"handle {name}", ActivityKind.Consumer, traceParent);
	}

	public override void Dispose()
	{
		_activities.Dispose();
		base.Dispose();
	}
}
#endif
