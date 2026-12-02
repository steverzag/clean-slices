#if (identity)
using Microsoft.AspNetCore.Identity;

namespace CleanSlices.Api.Configuration.Authentication.Identity;

// Identity's own messages repeat the email back to the client.
internal sealed class IdentityErrorMessages : IdentityErrorDescriber
{
	public override IdentityError DuplicateUserName(string userName) =>
		new() { Code = nameof(DuplicateUserName), Description = "This email is already in use." };

	public override IdentityError DuplicateEmail(string email) =>
		new() { Code = nameof(DuplicateEmail), Description = "This email is already in use." };
}
#endif
