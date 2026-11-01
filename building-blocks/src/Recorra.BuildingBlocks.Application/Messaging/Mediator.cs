using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

public sealed class Mediator(IServiceProvider serviceProvider) : ISender
{
    // Um pipeline por tipo de pedido, criado uma única vez por processo.
    private static readonly ConcurrentDictionary<Type, object> Pipelines = new();

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        where TResponse : Result, IResultFactory<TResponse>
    {
        ArgumentNullException.ThrowIfNull(request);

        var pipeline = (RequestPipeline<TResponse>)Pipelines.GetOrAdd(
            request.GetType(),
            static (requestType, responseType) => Activator.CreateInstance(
                typeof(RequestPipeline<,>).MakeGenericType(requestType, responseType))!,
            typeof(TResponse));

        return pipeline.Handle(request, serviceProvider, cancellationToken);
    }
}

/// <summary>Base não genérica no tipo do pedido, para o Mediator poder chamar.</summary>
internal abstract class RequestPipeline<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public abstract Task<TResponse> Handle(
        IRequest<TResponse> request, IServiceProvider serviceProvider, CancellationToken cancellationToken);
}

internal sealed class RequestPipeline<TRequest, TResponse> : RequestPipeline<TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public override Task<TResponse> Handle(
        IRequest<TResponse> request, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var typedRequest = (TRequest)request;
        var handler = serviceProvider.GetRequiredService<IRequestHandler<TRequest, TResponse>>();

        // O núcleo do pipeline é o handler.
        RequestHandlerDelegate<TResponse> next = () => handler.Handle(typedRequest, cancellationToken);

        // Envolve de dentro para fora: o PRIMEIRO behavior registrado fica por FORA.
        foreach (var behavior in serviceProvider.GetServices<IPipelineBehavior<TRequest, TResponse>>().Reverse())
        {
            var inner = next;
            next = () => behavior.Handle(typedRequest, inner, cancellationToken);
        }

        return next();
    }
}