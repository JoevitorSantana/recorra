using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

public static class IntegrationEventServiceCollectionExtensions
{
    /// <summary>Registra todos os IIntegrationEventHandler&lt;T&gt; do assembly (mesma técnica do AddMediator).</summary>
    public static IServiceCollection AddIntegrationEventHandlers(this IServiceCollection services, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var handlers = assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .SelectMany(type => type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
                .Select(i => (Interface: i, Implementation: type)));

        foreach (var (handlerInterface, implementation) in handlers)
            services.AddScoped(handlerInterface, implementation);

        return services;
    }
}