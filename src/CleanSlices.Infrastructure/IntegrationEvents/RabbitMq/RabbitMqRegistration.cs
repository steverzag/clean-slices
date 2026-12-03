#if (rabbitmq)
using CleanSlices.Infrastructure.IntegrationEvents.Broker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Trace;
using RabbitMQ.Client;

namespace CleanSlices.Infrastructure.IntegrationEvents.RabbitMq;

internal static class RabbitMqRegistration
{
	extension(IHostApplicationBuilder builder)
	{
		public IHostApplicationBuilder AddRabbitMq(string connectionName)
		{
			// Its IConnection publishes; the consumer opens a connection of its own from the same factory.
			builder.AddRabbitMQClient(connectionName);

			var services = builder.Services;
			services.AddOptions<BrokerOptions>().BindConfiguration(BrokerOptions.Section)
				.Validate(o => o.MaxDeliveries >= 1, "Messaging:MaxDeliveries must be at least 1.")
				.Validate(o => o.Prefetch >= 1, "Messaging:Prefetch must be at least 1.")
#if (!outbox)
				.Validate(o => o.PublishTimeout > TimeSpan.Zero, "Messaging:PublishTimeout must be more than zero.")
#endif
				.ValidateOnStart();
			services.TryAddSingleton<RabbitMqTopology>();
			services.Replace(ServiceDescriptor.Singleton<IMessageDispatcher, RabbitMqDispatcher>());
			services.AddHostedService<RabbitMqConsumer>();

			// The client traces publishing and delivery, and carries the trace in the message's traceparent header.
			services.AddOpenTelemetry().WithTracing(tracing => tracing.AddSource(RabbitMQActivitySource.PublisherSourceName, RabbitMQActivitySource.SubscriberSourceName));

			return builder;
		}
	}
}
#endif
