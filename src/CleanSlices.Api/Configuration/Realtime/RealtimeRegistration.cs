#if (signalr)
using System.Text.Json.Serialization;
#if (signalr_redis)
using CleanSlices.Infrastructure;
#endif
using CleanSlices.Infrastructure.Realtime;
#if (signalr_redis)
using StackExchange.Redis;
#endif

namespace CleanSlices.Api.Configuration.Realtime;

public static class RealtimeRegistration
{
	public const string HubsPath = "/hubs";
	public const string NotificationsHubPath = $"{HubsPath}/notifications";

	extension(IHostApplicationBuilder builder)
	{
		public IHostApplicationBuilder AddRealtime()
		{
			var signalR = builder.Services.AddSignalR()
				.AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
#if (signalr_redis)

			signalR.AddStackExchangeRedis(
				builder.Configuration.GetConnectionString(InfrastructureRegistration.CacheConnectionName)!,
				options =>
				{
					options.Configuration.ChannelPrefix = RedisChannel.Literal("cleanslices");

					// Keeps reconnecting in the background: otherwise every send waits for a new connection attempt.
					options.Configuration.AbortOnConnectFail = false;
				});
#endif
			builder.Services.AddScoped<IRealtimeNotifier, SignalRNotifier>();

			return builder;
		}
	}

	extension(WebApplication app)
	{
#if (authentication)
		// Browsers can't send headers on a WebSocket, so SignalR sends the token as ?access_token=.
		// Only hub requests are read this way: a token in a URL can end up in logs.
		public WebApplication UseHubAccessTokens()
		{
			app.Use((context, next) =>
			{
				if (context.Request.Path.StartsWithSegments(HubsPath)
					&& !context.Request.Headers.ContainsKey("Authorization")
					&& context.Request.Query.TryGetValue("access_token", out var token))
				{
					context.Request.Headers.Authorization = $"Bearer {token}";
				}

				return next(context);
			});

			return app;
		}

#endif
		public WebApplication MapRealtime()
		{
#if (authentication)
			// A connection would otherwise outlive its token.
			app.MapHub<NotificationsHub>(NotificationsHubPath, options => options.CloseOnAuthenticationExpiration = true);
#else
			app.MapHub<NotificationsHub>(NotificationsHubPath);
#endif
			return app;
		}
	}
}
#endif
