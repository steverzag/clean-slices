namespace CleanSlices.Core.Shared;

public sealed record FieldError(string Field, string Description);

public static class ValidationFailure
{
	public const string Code = "Validation.Failed";
	public const string Description = "One or more validation errors occurred.";
}
