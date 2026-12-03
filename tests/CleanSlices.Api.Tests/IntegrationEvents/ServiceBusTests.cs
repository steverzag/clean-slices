#if (servicebus)
using System.Net;
using CleanSlices.Api.Tests.Infrastructure;
using CleanSlices.Infrastructure;
#if (!outbox)
using CleanSlices.Infrastructure.IntegrationEvents;
using CleanSlices.Infrastructure.Persistence;
using CleanSlices.Infrastructure.Persistence.AfterCommit;
#endif
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CleanSlices.Api.Tests.IntegrationEvents;

public class ServiceBusTests(ApiFactory factory)
{
	private static readonly string ConnectionSetting = $"ConnectionStrings:{InfrastructureRegistration.MessagingConnectionName}";

	private CancellationToken Ct => TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_health_check_reports_a_missing_subscription()
	{
		await using var host = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Messaging:Subscription", "no-such-subscription");
			ApiFactory.WithoutConsumer(builder);
		});

		var response = await host.CreateClient().GetAsync("/health", Ct);

		Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
	}
#if (!outbox)

	// The client's own retries would hold the request for minutes.
	[Theory]
	[InlineData("localhost:1")]
	[InlineData("10.255.255.1")]
	public async Task A_broker_that_cant_be_reached_doesnt_hold_the_save(string address)
	{
		await using var host = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting(ConnectionSetting, $"Endpoint=sb://{address};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");
			builder.UseSetting("Messaging:PublishTimeout", "00:00:01");
			ApiFactory.WithoutConsumer(builder);
		});

		await using var scope = host.Services.CreateAsyncScope();
		var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		scope.ServiceProvider.GetRequiredService<AfterCommitActions>().Start(context);
		await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().Publish(new TestEvent(Guid.NewGuid()), Ct);

		var saving = context.SaveChangesAsync(Ct);

		Assert.Same(saving, await Task.WhenAny(saving, Task.Delay(TimeSpan.FromSeconds(15), Ct)));
		await saving;
	}
#endif
}
#endif
