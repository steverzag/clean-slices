#if (message_broker && !outbox)
using CleanSlices.Api.Features.Users;
using CleanSlices.Api.Tests.Infrastructure;
using CleanSlices.Api.Tests.IntegrationEvents;
using CleanSlices.Infrastructure.IntegrationEvents.Users;

namespace CleanSlices.Api.Tests.Features.Users;

// The whole path: the request's save, the domain event, the integration event sent after the commit,
// the broker, and the handler in the consumer.
public class UserBrokerTests(ApiFactory factory)
{
	private readonly HttpClient _client = factory.CreateClient();

	[Fact]
	public async Task Creating_a_user_sends_the_welcome_email_through_the_broker()
	{
		var email = $"ana.{Guid.NewGuid():N}@example.com";
		var response = await _client.Post("/users", new CreateUser.CreateUserRequest("Ana", email));
		var user = await response.Content.ReadAsAsync<CreateUser.CreateUserResponse>();

		var handled = await HandledEvents.WaitForAsync(
			h => h.Event is UserCreatedIntegrationEvent e && e.UserId == user.Id && h.Handler == typeof(SendWelcomeEmailHandler).FullName,
			TestContext.Current.CancellationToken);

		Assert.NotNull(handled);
	}
}
#endif
