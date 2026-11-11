namespace CleanSlices.Api.Configuration;

internal sealed class ProblemDetailsDefaults
{
	internal const string RFC400Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1";
	internal const string RFC403Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4";
	internal const string RFC404Type = "https://tools.ietf.org/html/rfc9110#section-15.5.5";
	internal const string RFC409Type = "https://tools.ietf.org/html/rfc9110#section-15.5.10";
	internal const string RFC422Type = "https://tools.ietf.org/html/rfc9110#section-15.5.21";
	internal const string RFC500Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1";
	internal const string RFC503Type = "https://tools.ietf.org/html/rfc9110#section-15.6.4";
	internal const string RFC500Title = "Server Error";
	internal const string RFC500Details = "An unexpected error occurred.";
}
