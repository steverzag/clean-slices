#if (validation)
using CleanSlices.Core.Shared;
using FluentValidation;

namespace CleanSlices.Api.Configuration.Validation;

public static class RequestValidation
{
	extension(IServiceCollection services)
	{
		public IServiceCollection AddRequestValidation() =>
			services.AddValidatorsFromAssembly(typeof(RequestValidation).Assembly, includeInternalTypes: true);
	}

	// Added once to every endpoint: an endpoint with no validated argument gets no filter at all.
	public static EndpointFilterDelegate Factory(EndpointFilterFactoryContext context, EndpointFilterDelegate next)
	{
		var registered = context.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
		var validated = context.MethodInfo.GetParameters()
			.Select((parameter, index) => (Index: index, Validator: typeof(IValidator<>).MakeGenericType(parameter.ParameterType)))
			.Where(argument => registered.IsService(argument.Validator))
			.ToList();

		if (validated.Count == 0)
		{
			return next;
		}

		return async invocation =>
		{
			var errors = new Dictionary<string, string[]>();
			foreach (var (index, validatorType) in validated)
			{
				if (invocation.Arguments[index] is not { } argument)
				{
					continue;
				}

				var validator = (IValidator)invocation.HttpContext.RequestServices.GetRequiredService(validatorType);
				var result = await validator.ValidateAsync(new ValidationContext<object>(argument), invocation.HttpContext.RequestAborted);
				foreach (var (field, messages) in result.ToDictionary())
				{
					errors[field] = [.. errors.GetValueOrDefault(field, []), .. messages];
				}
			}

			return errors.Count == 0
				? await next(invocation)
				// The same response as the domain's own validation, so clients can't tell which one rejected a request.
				: Results.ValidationProblem(errors, detail: ValidationFailure.Description, title: ValidationFailure.Code, type: ProblemDetailsDefaults.RFC400Type);
		};
	}
}
#endif
