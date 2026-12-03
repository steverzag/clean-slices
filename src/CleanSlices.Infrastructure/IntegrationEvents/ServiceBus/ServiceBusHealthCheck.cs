#if (servicebus)
using Azure.Messaging.ServiceBus;
using CleanSlices.Infrastructure.IntegrationEvents.Broker;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace CleanSlices.Infrastructure.IntegrationEvents.ServiceBus;

// Peeks at the app's subscription: unhealthy when Service Bus can't be reached or the topic or subscription is missing.
// Not Aspire's topic check: it uses the management API, which the emulator doesn't serve.
internal sealed class ServiceBusHealthCheck(ServiceBusClient client, IOptions<BrokerOptions> options) : IHealthCheck
{
	public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
	{
		var settings = options.Value;
		try
		{
			await using var receiver = client.CreateReceiver(settings.Topic, settings.Subscription);
			await receiver.PeekMessageAsync(cancellationToken: cancellationToken);
			return HealthCheckResult.Healthy();
		}
		catch (Exception ex)
		{
			return new HealthCheckResult(context.Registration.FailureStatus, $"Can't read subscription {settings.Topic}/{settings.Subscription}.", ex);
		}
	}
}
#endif
