#if (rabbitmq)
using System.Collections.Concurrent;
using System.Text;
using CleanSlices.Infrastructure.IntegrationEvents.Broker;
using RabbitMQ.Client;

namespace CleanSlices.Infrastructure.IntegrationEvents.RabbitMq;

// Sends to the exchange and waits for the broker's confirmation: when this returns, RabbitMQ has the message.
// Channels are reused: opening one per message costs three more round trips.
internal sealed class RabbitMqDispatcher(IConnection connection, RabbitMqTopology topology, IntegrationEventSerializer serializer) : IMessageDispatcher, IAsyncDisposable
{
	private const int IdleChannels = 8;
	private static readonly CreateChannelOptions Confirmed = new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
	private readonly ConcurrentBag<IChannel> _channels = [];

	public async Task Dispatch(IntegrationEventMessage message, CancellationToken ct)
	{
		await topology.EnsureAsync(connection, ct);

		var (name, payload) = serializer.Serialize(message.Event);
		var properties = new BasicProperties
		{
			MessageId = message.Id.ToString(),
			Type = name,
			ContentType = BrokerMessage.ContentType,
			Persistent = true,
		};

		var channel = await TakeChannelAsync(ct);
		try
		{
			await channel.BasicPublishAsync(topology.Exchange, routingKey: name, mandatory: false, properties, Encoding.UTF8.GetBytes(payload), ct);
		}
		catch
		{
			// It may still wait for a confirmation that will never come: not reused.
			Discard(channel);
			throw;
		}

		if (_channels.Count < IdleChannels)
		{
			_channels.Add(channel);
		}
		else
		{
			await channel.DisposeAsync();
		}
	}

	private async Task<IChannel> TakeChannelAsync(CancellationToken ct)
	{
		while (_channels.TryTake(out var channel))
		{
			if (channel.IsOpen)
			{
				return channel;
			}

			Discard(channel);
		}

		return await connection.CreateChannelAsync(Confirmed, ct);
	}

	// Not awaited: closing waits for the broker, which may be the reason the channel is discarded.
	private static void Discard(IChannel channel) =>
		_ = channel.DisposeAsync().AsTask().ContinueWith(static _ => { }, TaskScheduler.Default);

	public async ValueTask DisposeAsync()
	{
		while (_channels.TryTake(out var channel))
		{
			await channel.DisposeAsync();
		}
	}
}
#endif
