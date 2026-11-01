using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var startedAt = Stopwatch.GetTimestamp();

        logger.LogInformation("Processando {RequestName}", requestName);

        var response = await next();
        var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

        if (response.IsFailure)
        {
            logger.LogWarning(
                "{RequestName} falhou em {ElapsedMs:0} ms: {ErrorCode} - {ErrorMessage}",
                requestName, elapsedMs, response.Error.Code, response.Error.Message);
        }
        else
        {
            logger.LogInformation("{RequestName} concluído em {ElapsedMs:0} ms", requestName, elapsedMs);
        }

        return response;
    }
}