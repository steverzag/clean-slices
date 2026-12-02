#if (identity)
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace CleanSlices.Api.Configuration.Authentication.Identity;

// Describes the login in the OpenAPI document, so API reference pages can send the token.
internal sealed class IdentityOpenApi : IOpenApiDocumentTransformer, IOpenApiOperationTransformer
{
	public const string SchemeName = "identity";

	public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
	{
		document.Components ??= new OpenApiComponents();
		document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
		document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
		{
			Type = SecuritySchemeType.Http,
			Scheme = "bearer",
			Description = $"The accessToken from POST {IdentityAuthentication.RoutePrefix}/login.",
		};

		return Task.CompletedTask;
	}

	// Per operation, not for the whole document: register, login and refresh need no token.
	public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
	{
		if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
		{
			operation.Security ??= [];
			operation.Security.Add(new OpenApiSecurityRequirement
			{
				[new OpenApiSecuritySchemeReference(SchemeName, context.Document)] = []
			});
		}

		return Task.CompletedTask;
	}
}
#endif
