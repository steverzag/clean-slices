#if (keycloak)
namespace CleanSlices.Api.Configuration.Authentication.Keycloak;

// The AppHost sets the authority to its own Keycloak's realm; set Authentication:Keycloak:Authority for any other.
public sealed class KeycloakOptions
{
	public const string Section = "Authentication:Keycloak";

	public string Authority { get; set; } = "";
	public string Audience { get; set; } = "cleanslices-api";
}
#endif
