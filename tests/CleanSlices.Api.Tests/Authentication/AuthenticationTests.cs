#if (authentication)
using System.Net;
using System.Net.Http.Headers;
#if (identity)
using System.Net.Http.Json;
using System.Text.Json;
#endif
#if (entra)
using CleanSlices.Api.Configuration.Authentication.Entra;
#endif
#if (identity)
using CleanSlices.Api.Configuration.Authentication.Identity;
#endif
#if (keycloak)
using CleanSlices.Api.Configuration.Authentication.Keycloak;
using System.Security.Claims;
#endif
using CleanSlices.Api.Tests.Infrastructure;
using CleanSlices.Infrastructure.CurrentUser;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#if (!identity)
using Microsoft.IdentityModel.JsonWebTokens;
#endif

namespace CleanSlices.Api.Tests.Authentication;

public class AuthenticationTests(ApiFactory factory) : IAsyncDisposable
{
	private WebApplication? _app;

	[Fact]
	public async Task Health_checks_and_the_OpenAPI_document_need_no_login()
	{
		var client = Anonymous(factory.CreateClient());

		var alive = await client.GetAsync("/alive", TestContext.Current.CancellationToken);
		var document = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
		Assert.Equal(HttpStatusCode.OK, document.StatusCode);
		Assert.Contains("securitySchemes", await document.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
	}
#if (keycloak || entra)

	[Fact]
	public async Task The_OpenAPI_login_names_the_client_for_API_reference_pages()
	{
		var client = Anonymous(factory.CreateClient());

		var document = await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

		Assert.Contains("\"x-scalar-client-id\"", document);
		Assert.Contains("\"x-usePkce\": \"SHA-256\"", document);
	}
#endif
	//#if (samples)

	[Fact]
	public async Task Endpoints_without_a_login_get_401_as_problem_details()
	{
		var client = Anonymous(factory.CreateClient());

		var response = await client.GetAsync("/users", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
	}
	//#endif
#if (identity)

	[Fact]
	public async Task Account_endpoints_need_no_login_except_manage()
	{
		var anonymous = Anonymous(factory.CreateClient());
		var account = new { email = $"{Guid.NewGuid():N}@example.com", password = "Account-Passw0rd!" };

		var register = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);
		var infoWithoutLogin = await anonymous.GetAsync($"{IdentityAuthentication.RoutePrefix}/manage/info", TestContext.Current.CancellationToken);
		var infoWithLogin = await factory.CreateClient().GetAsync($"{IdentityAuthentication.RoutePrefix}/manage/info", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, register.StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, infoWithoutLogin.StatusCode);
		Assert.Equal(HttpStatusCode.OK, infoWithLogin.StatusCode);
	}

	[Fact]
	public async Task A_refresh_token_gets_a_new_access_token()
	{
		var anonymous = Anonymous(factory.CreateClient());
		var account = new { email = $"{Guid.NewGuid():N}@example.com", password = "Account-Passw0rd!" };
		await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);
		var login = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/login", account, TestContext.Current.CancellationToken);
		var refreshToken = (await login.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("refreshToken").GetString();

		var refreshed = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/refresh", new { refreshToken }, TestContext.Current.CancellationToken);
		var accessToken = (await refreshed.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("accessToken").GetString();
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		var info = await client.GetFromJsonAsync<JsonElement>($"{IdentityAuthentication.RoutePrefix}/manage/info", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
		Assert.Equal(account.email, info.GetProperty("email").GetString());
	}

	[Fact]
	public async Task Registering_a_taken_email_does_not_repeat_it()
	{
		var anonymous = Anonymous(factory.CreateClient());
		var account = new { email = $"{Guid.NewGuid():N}@example.com", password = "Account-Passw0rd!" };
		await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);

		var again = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
		Assert.DoesNotContain(account.email, await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task Passwords_need_eight_characters()
	{
		var anonymous = Anonymous(factory.CreateClient());
		var account = new { email = $"{Guid.NewGuid():N}@example.com", password = "Pa5s-wd" };

		var register = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);
		var errors = (await register.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("errors");

		Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
		Assert.True(errors.TryGetProperty("passwordTooShort", out _));
	}

	[Fact]
	public async Task A_cookie_login_gets_400()
	{
		var anonymous = Anonymous(factory.CreateClient());
		var account = new { email = $"{Guid.NewGuid():N}@example.com", password = "Account-Passw0rd!" };
		await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/register", account, TestContext.Current.CancellationToken);

		var login = await anonymous.PostAsJsonAsync($"{IdentityAuthentication.RoutePrefix}/login?useCookies=true", account, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
		Assert.Equal("application/problem+json", login.Content.Headers.ContentType?.MediaType);
	}

	[Fact]
	public async Task The_OpenAPI_document_asks_for_a_token_only_where_a_login_is_needed()
	{
		var client = Anonymous(factory.CreateClient());

		var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", TestContext.Current.CancellationToken)).GetProperty("paths");

		Assert.False(paths.GetProperty($"{IdentityAuthentication.RoutePrefix}/login").GetProperty("post").TryGetProperty("security", out _));
		Assert.True(paths.GetProperty($"{IdentityAuthentication.RoutePrefix}/manage/info").GetProperty("get").TryGetProperty("security", out _));
	}
#endif

	[Fact]
	public async Task An_invalid_token_gets_401()
	{
		var client = await StartAsync();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");

		var response = await client.GetAsync("/me", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task The_current_user_is_the_login_ID()
	{
		var token = await factory.LoginAsync(TestUsers.User);
		var client = await StartAsync(token);

		var userId = await client.GetStringAsync("/me", TestContext.Current.CancellationToken);

#if (identity)
		Assert.Equal(await factory.UserIdAsync(TestUsers.User), userId);
#elif (entra)
		// The object ID, not the subject: Entra's subject differs per app.
		Assert.Equal(new JsonWebToken(token).GetClaim("oid").Value, userId);
#else
		Assert.Equal(new JsonWebToken(token).Subject, userId);
#endif
	}

	[Fact]
	public async Task Provider_roles_become_role_claims()
	{
		var admin = await StartAsync(await factory.LoginAsync(TestUsers.Admin));
		var user = await StartAsync(await factory.LoginAsync(TestUsers.User));

		var asAdmin = await admin.GetAsync("/admin", TestContext.Current.CancellationToken);
		var asUser = await user.GetAsync("/admin", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, asAdmin.StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
	}
#if (keycloak)

	[Fact]
	public async Task The_user_name_is_the_username()
	{
		var client = await StartAsync(await factory.LoginAsync(TestUsers.User));

		var name = await client.GetStringAsync("/name", TestContext.Current.CancellationToken);

		Assert.Equal(TestUsers.User, name);
	}

	[Fact]
	public async Task Tokens_for_another_client_get_401()
	{
		// admin-cli is in every realm; its tokens don't name the API in aud.
		var client = await StartAsync(await factory.LoginAsync(TestUsers.User, clientId: "admin-cli"));

		var response = await client.GetAsync("/me", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}
#endif
#if (entra)

	[Fact]
	public async Task Tokens_need_the_API_scope_or_an_app_role()
	{
		var user = ApiFactory.ObjectId(TestUsers.User);
		var app = Guid.NewGuid().ToString();
		var otherScope = await StartAsync(factory.SignEntraToken(new() { ["oid"] = user, ["scp"] = "some.other.scope" }));
		var appWithoutPermission = await StartAsync(factory.SignEntraToken(new() { ["oid"] = app, ["idtyp"] = "app" }));
		var appWithPermission = await StartAsync(factory.SignEntraToken(new() { ["oid"] = app, ["idtyp"] = "app", ["roles"] = new[] { TestUsers.AdminRole } }));

		var withOtherScope = await otherScope.GetAsync("/me", TestContext.Current.CancellationToken);
		var withoutPermission = await appWithoutPermission.GetAsync("/me", TestContext.Current.CancellationToken);
		var withPermission = await appWithPermission.GetAsync("/me", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, withOtherScope.StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, withoutPermission.StatusCode);
		Assert.Equal(HttpStatusCode.OK, withPermission.StatusCode);
	}

	[Fact]
	public async Task Tokens_without_an_object_ID_get_401()
	{
		var client = await StartAsync(factory.SignEntraToken(new() { ["sub"] = "pairwise-subject", ["scp"] = new EntraOptions().Scope }));

		var response = await client.GetAsync("/me", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}
#endif

	private static HttpClient Anonymous(HttpClient client)
	{
		client.DefaultRequestHeaders.Authorization = null;
		return client;
	}

	// A small app with the option's authentication and two probe endpoints, so roles and the user ID can be checked.
	private async Task<HttpClient> StartAsync(string? token = null)
	{
		if (_app is null)
		{
			var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
			builder.WebHost.UseTestServer();
#if (keycloak)
			builder.Configuration[$"{KeycloakOptions.Section}:Authority"] = factory.KeycloakAuthority;
			builder.AddKeycloakAuthentication();
#elif (entra)
			factory.UseEntraSettings(builder.Configuration);
			builder.AddEntraAuthentication();
			factory.TrustTestTokens(builder.Services);
#elif (identity)
			// The probe app reads tokens only; Identity's stores (and their AppDbContext) are never resolved.
			builder.Host.UseDefaultServiceProvider(options => options.ValidateOnBuild = false);
			builder.AddIdentityAuthentication();
			factory.ShareTokenKeys(builder.Services);
#endif

			_app = builder.Build();
			_app.UseAuthentication();
			_app.UseAuthorization();
			_app.MapGet("/me", (ICurrentUser user) => user.UserId);
#if (keycloak)
			_app.MapGet("/name", (ClaimsPrincipal user) => user.Identity?.Name);
#endif
			_app.MapGet("/admin", () => "ok").RequireAuthorization(policy => policy.RequireRole(TestUsers.AdminRole));
			await _app.StartAsync(TestContext.Current.CancellationToken);
		}

		var client = _app.GetTestClient();
		if (token is not null)
		{
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
		}

		return client;
	}

	public async ValueTask DisposeAsync()
	{
		if (_app is not null)
		{
			await _app.DisposeAsync();
		}

		GC.SuppressFinalize(this);
	}
}
#endif
