#if (identity)
using CleanSlices.Infrastructure.Identity;
using CleanSlices.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.OpenApi;

namespace CleanSlices.Api.Configuration.Authentication.Identity;

public static class IdentityAuthentication
{
	public const string RoutePrefix = "/account";

	extension(IHostApplicationBuilder builder)
	{
		// Bearer tokens only: an API has no use for Identity's cookies.
		public IHostApplicationBuilder AddIdentityAuthentication()
		{
			builder.Services.AddAuthentication(IdentityConstants.BearerScheme)
				.AddBearerToken(IdentityConstants.BearerScheme);

			builder.Services.AddIdentityCore<AppUser>(options => options.Password.RequiredLength = 8)
				.AddRoles<IdentityRole>()
				.AddEntityFrameworkStores<AppDbContext>()
				.AddErrorDescriber<IdentityErrorMessages>()
				.AddApiEndpoints();

			builder.Services.AddLoginRequired();
			builder.Services.Configure<OpenApiOptions>("v1", options =>
			{
				options.AddDocumentTransformer<IdentityOpenApi>();
				options.AddOperationTransformer<IdentityOpenApi>();
			});

			return builder;
		}
	}

	extension(IEndpointRouteBuilder app)
	{
		// register, login, refresh, confirmEmail, resendConfirmationEmail, forgotPassword, resetPassword and manage/*.
		public IEndpointConventionBuilder MapIdentityEndpoints()
		{
			var account = app.MapGroup(RoutePrefix).WithTags("Account").MapIdentityApi<AppUser>();

			// Identity's endpoints don't opt out of the fallback policy: open all but those that require a login (manage/*).
			// Finally runs after the manage group's RequireAuthorization.
			account.Finally(endpoint =>
			{
				if (!endpoint.Metadata.OfType<IAuthorizeData>().Any())
				{
					endpoint.Metadata.Add(new AllowAnonymousAttribute());
				}
			});

			// Only bearer tokens are set up: a cookie login would fail with a 500.
			account.AddEndpointFilter(async (context, next) =>
			{
				var query = context.HttpContext.Request.Query;
				if (IsTrue(query["useCookies"]) || IsTrue(query["useSessionCookies"]))
				{
					return TypedResults.Problem(
						title: "Account.CookiesNotSupported",
						detail: "Only bearer tokens are supported: log in without useCookies or useSessionCookies.",
						statusCode: StatusCodes.Status400BadRequest);
				}

				return await next(context);
			});

			return account;
		}
	}

	private static bool IsTrue(string? value) => bool.TryParse(value, out var result) && result;
}
#endif
