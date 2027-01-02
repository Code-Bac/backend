using CodeBac.Application.Common;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Executes registered FluentValidation <see cref="IValidator{T}"/> instances for action arguments
/// after ASP.NET Core model binding, raising <see cref="ValidationAppException"/> on failure.
/// </summary>
public sealed class FluentValidationActionFilter : IAsyncActionFilter
{
    private readonly IServiceProvider _serviceProvider;

    public FluentValidationActionFilter(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.ModelState.IsValid)
        {
            await next();
            return;
        }

        var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (_, argument) in context.ActionArguments)
        {
            if (argument is null)
            {
                continue;
            }

            var validatorType = typeof(IValidator<>).MakeGenericType(argument.GetType());
            if (_serviceProvider.GetService(validatorType) is not IValidator validator)
            {
                continue;
            }

            var validationContext = new ValidationContext<object>(argument);
            var result = await validator.ValidateAsync(validationContext, context.HttpContext.RequestAborted);
            if (result.IsValid)
            {
                continue;
            }

            foreach (var failure in result.Errors)
            {
                var field = string.IsNullOrWhiteSpace(failure.PropertyName)
                    ? "request"
                    : char.ToLowerInvariant(failure.PropertyName[0]) + failure.PropertyName[1..];
                if (!errors.TryGetValue(field, out var list))
                {
                    list = [];
                    errors[field] = list;
                }
                if (!list.Contains(failure.ErrorMessage))
                {
                    list.Add(failure.ErrorMessage);
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                errors.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), StringComparer.Ordinal));
        }

        await next();
    }
}

