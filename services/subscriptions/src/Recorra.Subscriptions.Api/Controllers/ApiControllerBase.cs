using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Subscriptions.Api.Controllers;

[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>Sucesso com valor: o chamador decide a resposta (200, 201...).</summary>
    protected IActionResult ToActionResult<TValue>(Result<TValue> result, Func<TValue, IActionResult> onSuccess)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);

        return result.IsSuccess ? onSuccess(result.Value) : ErrorResult(result.Error);
    }

    /// <summary>Sucesso sem valor: 204 No Content.</summary>
    protected IActionResult ToActionResult(Result result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.IsSuccess ? NoContent() : ErrorResult(result.Error);
    }

    protected ObjectResult ErrorResult(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var statusCode = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.BusinessRule => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status500InternalServerError,
        };

        ProblemDetails problem;

        if (error.Type == ErrorType.Validation)
        {
            var modelState = new ModelStateDictionary();
            foreach (var (field, messages) in error.ValidationErrors)
            {
                // "Name" (FluentValidation) → "name" (como o campo aparece no JSON)
                var jsonField = JsonNamingPolicy.CamelCase.ConvertName(field);
                foreach (var message in messages)
                    modelState.AddModelError(jsonField, message);
            }

            problem = ProblemDetailsFactory.CreateValidationProblemDetails(
                HttpContext, modelState, statusCode, title: error.Message);
        }
        else
        {
            problem = ProblemDetailsFactory.CreateProblemDetails(
                HttpContext, statusCode, title: TitleFor(error.Type), detail: error.Message);
        }

        problem.Extensions["code"] = error.Code;

        var result = new ObjectResult(problem) { StatusCode = statusCode };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }

    private static string TitleFor(ErrorType type) => type switch
    {
        ErrorType.NotFound => "Recurso não encontrado",
        ErrorType.Conflict => "Conflito com o estado atual",
        ErrorType.BusinessRule => "Regra de negócio violada",
        _ => "Erro",
    };
}