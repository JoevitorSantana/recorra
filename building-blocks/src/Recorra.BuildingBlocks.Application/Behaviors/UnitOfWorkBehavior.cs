using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// Faz o commit ao final de um COMANDO bem-sucedido. Consultas e comandos que
/// falharam nunca fazem commit.
/// </summary>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IBaseCommand)
            return await next();

        var response = await next();

        if (response.IsSuccess)
            await unitOfWork.CommitAsync(cancellationToken);

        return response;
    }
}
