using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.BuildingBlocks.Messaging.Serialization;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddKafkaMessaging(this IServiceCollection services, Action<KafkaOptions> configure)
    {
        services.Configure(configure);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKafkaProducer, KafkaProducer>();
        services.TryAddSingleton(new IntegrationEventTypeRegistry(typeof(IIntegrationEvent).Assembly));
        return services;
    }
}