#if (identity)
using CleanSlices.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace CleanSlices.Api.Configuration.Authentication.Identity;

// dotnet run -- make-admin <email>: gives a registered account the admin role, then exits.
public static class IdentityAdminCommand
{
	public const string Name = "make-admin";

	extension(IServiceProvider services)
	{
		public async Task MakeAdminAsync(string email)
		{
			using var scope = services.CreateScope();
			var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
			var user = await users.FindByEmailAsync(email)
				?? throw new InvalidOperationException($"No account is registered with {email}.");
			if (await users.IsInRoleAsync(user, AppRoles.Admin))
			{
				return;
			}

			var result = await users.AddToRoleAsync(user, AppRoles.Admin);
			if (!result.Succeeded)
			{
				throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
			}
		}
	}
}
#endif
