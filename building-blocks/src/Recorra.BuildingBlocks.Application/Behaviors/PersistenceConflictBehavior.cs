using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// Converte conflitos detectados no commit (concorrência otimista e unicidade)
/// em Result do tipo Conflict (HTTP 409).
/// </summary>
public sealed class PersistenceConflictBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        try
        {
            return await next();
        }
        catch (ConcurrencyConflictException exception)
        {
            return TResponse.Failure(Error.Conflict("concurrency_conflict", exception.Message));
        }
        catch (UniqueConstraintViolationException exception)
        {
            return TResponse.Failure(Error.Conflict("unique_constraint_violation", exception.Message));
        }
    }
}