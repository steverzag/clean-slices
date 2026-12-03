#if (rabbitmq)
using System.Net;
using CleanSlices.Api.Tests.Infrastructure;
using CleanSlices.Infrastructure;
#if (!outbox)
using CleanSlices.Infrastructure.IntegrationEvents;
using CleanSlices.Infrastructure.IntegrationEvents.RabbitMq;
using CleanSlices.Infrastructure.Persistence;
using CleanSlices.Infrastructure.Persistence.AfterCommit;
#endif
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#if (!outbox)
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
#endif

namespace CleanSlices.Api.Tests.IntegrationEvents;

public class RabbitMqTests(ApiFactory factory)
{
	private static readonly string ConnectionSetting = $"ConnectionStrings:{InfrastructureRegistration.MessagingConnectionName}";

	private CancellationToken Ct => TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_api_runs_while_rabbitmq_cant_be_reached()
	{
		await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(ConnectionSetting, "amqp://guest:guest@localhost:1"));

		var response = await host.CreateClient().GetAsync("/alive", Ct);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		await Task.Delay(TimeSpan.FromSeconds(2), Ct);
		Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
	}

	[Theory]
	[InlineData("MaxDeliveries")]
	[InlineData("Prefetch")]
	public void A_setting_of_zero_stops_the_api_at_start(string setting)
	{
		using var host = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting($"Messaging:{setting}", "0");
			ApiFactory.WithoutConsumer(builder);
		});

		var error = Assert.ThrowsAny<Exception>(() => host.Services);

		Assert.Contains($"Messaging:{setting}", error.ToString());
	}
#if (!outbox)

	// Its own broker: the alarm blocks every connection that publishes.
	[Fact]
	public async Task A_broker_that_blocks_publishers_doesnt_hold_the_save()
	{
		await using var broker = new RabbitMqBuilder("rabbitmq:4.1-management").Build();
		await broker.StartAsync(Ct);
		await using var host = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting(ConnectionSetting, broker.GetConnectionString());
			builder.UseSetting("Messaging:PublishTimeout", "00:00:01");
			ApiFactory.WithoutConsumer(builder);
		});
		await host.Services.GetRequiredService<RabbitMqTopology>().EnsureAsync(host.Services.GetRequiredService<IConnection>(), Ct);

		await SetDiskAlarmAsync(broker, on: true);
		try
		{
			await using var scope = host.Services.CreateAsyncScope();
			var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			scope.ServiceProvider.GetRequiredService<AfterCommitActions>().Start(context);
			await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().Publish(new TestEvent(Guid.NewGuid()), Ct);

			var saving = context.SaveChangesAsync(Ct);

			Assert.Same(saving, await Task.WhenAny(saving, Task.Delay(TimeSpan.FromSeconds(15), Ct)));
			await saving;
		}
		finally
		{
			await SetDiskAlarmAsync(broker, on: false);
		}
	}

	private async Task SetDiskAlarmAsync(RabbitMqContainer broker, bool on)
	{
		await broker.ExecAsync(["rabbitmqctl", "set_disk_free_limit", on ? "10000GB" : "1MB"], Ct);

		var deadline = DateTime.UtcNow.AddSeconds(30);
		while (DateTime.UtcNow < deadline)
		{
			var alarms = await broker.ExecAsync(["rabbitmq-diagnostics", "-q", "alarms"], Ct);
			if (alarms.Stdout.Contains("disk", StringComparison.OrdinalIgnoreCase) == on)
			{
				return;
			}

			await Task.Delay(200, Ct);
		}

		throw new TimeoutException($"The disk alarm didn't turn {(on ? "on" : "off")}.");
	}
#endif
}
#endif
