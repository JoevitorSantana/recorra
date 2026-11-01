using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// O domínio falha rápido com DomainException (Parte 1). Aqui, na borda da Application,
/// a exceção vira um Result do tipo BusinessRule, e quem chama não precisa conhecê-la.
/// </summary>
public sealed class DomainExceptionBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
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
        catch (DomainException exception)
        {
            return TResponse.Failure(Error.BusinessRule("business_rule_violation", exception.Message));
        }
    }
}