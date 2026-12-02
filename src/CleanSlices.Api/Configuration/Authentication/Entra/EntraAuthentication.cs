#if (entra)
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.OpenApi;
using System.Security.Claims;

namespace CleanSlices.Api.Configuration.Authentication.Entra;

public static class EntraAuthentication
{
	// The claims arrive under these names when inbound claims are mapped (the default), and under the short ones when not.
	private const string ObjectIdClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";
	private const string ScopeClaim = "http://schemas.microsoft.com/identity/claims/scope";

	extension(IHostApplicationBuilder builder)
	{
		public IHostApplicationBuilder AddEntraAuthentication()
		{
			var entra = builder.Configuration.GetSection(EntraOptions.Section).Get<EntraOptions>() ?? new();
			if (string.IsNullOrWhiteSpace(entra.TenantId) || string.IsNullOrWhiteSpace(entra.ClientId))
			{
				throw new InvalidOperationException(
					$"Set {EntraOptions.Section}:TenantId and {EntraOptions.Section}:ClientId to your app registration's IDs (see docs/authentication.md).");
			}

			builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
				.AddJwtBearer(options =>
				{
					options.Authority = entra.Authority;
					options.TokenValidationParameters.ValidIssuers = entra.Issuers;
					options.TokenValidationParameters.ValidAudiences = entra.Audiences;
					options.Events.OnTokenValidated = context => CheckToken(context, entra.Scope);
				});

			builder.Services.AddLoginRequired();
			builder.Services.Configure<OpenApiOptions>("v1", options =>
				options.AddDocumentTransformer(new EntraOpenApi(entra)));

			return builder;
		}
	}

	// Any app in the tenant can get a token for the API: accept only a user signed in with the API's scope,
	// or a token carrying one of the API's app roles (a user's role or an app's permission).
	// Entra's subject differs per app; the object ID is the user's ID in the tenant.
	private static Task CheckToken(TokenValidatedContext context, string scope)
	{
		if (context.Principal?.Identity is not ClaimsIdentity identity)
		{
			context.Fail("The token has no identity.");
			return Task.CompletedTask;
		}

		var scopes = identity.FindAll(c => c.Type is "scp" or ScopeClaim)
			.SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
		var hasAppRole = identity.HasClaim(c => c.Type is "roles" or ClaimTypes.Role);
		if (!scopes.Contains(scope) && !hasAppRole)
		{
			context.Fail($"The token has neither the {scope} scope nor an app role.");
			return Task.CompletedTask;
		}

		if (identity.FindFirst(c => c.Type is "oid" or ObjectIdClaim) is not { } objectId)
		{
			context.Fail("The token has no object ID (oid).");
			return Task.CompletedTask;
		}

		foreach (var subject in identity.FindAll(ClaimTypes.NameIdentifier).ToList())
		{
			identity.RemoveClaim(subject);
		}

		identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, objectId.Value));
		return Task.CompletedTask;
	}
}
#endif
