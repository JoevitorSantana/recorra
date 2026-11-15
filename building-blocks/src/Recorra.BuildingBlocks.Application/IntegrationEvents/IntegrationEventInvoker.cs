using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

/// <summary>
/// Chama o IIntegrationEventHandler&lt;T&gt; certo para um evento cujo tipo só é conhecido
/// em tempo de execução. Mesma técnica do Mediator (Parte 2): reflection uma vez, cache depois.
/// </summary>
public static class IntegrationEventInvoker
{
    private static readonly MethodInfo TypedInvokeMethod = typeof(IntegrationEventInvoker)
        .GetMethod(nameof(InvokeTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task<Result>>>
        Invokers = new();

    public static Type HandlerTypeFor(Type eventType) =>
        typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);

    public static Task<Result> InvokeAsync(
        IServiceProvider serviceProvider, IIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var invoker = Invokers.GetOrAdd(
            integrationEvent.GetType(),
            static eventType => TypedInvokeMethod
                .MakeGenericMethod(eventType)
                .CreateDelegate<Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task<Result>>>());

        return invoker(serviceProvider, integrationEvent, cancellationToken);
    }

    private static Task<Result> InvokeTypedAsync<TEvent>(
        IServiceProvider serviceProvider, IIntegrationEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        var handler = serviceProvider.GetService<IIntegrationEventHandler<TEvent>>();

        return handler is null
            ? Task.FromResult(Result.Success())
            : handler.Handle((TEvent)integrationEvent, cancellationToken);
    }
}