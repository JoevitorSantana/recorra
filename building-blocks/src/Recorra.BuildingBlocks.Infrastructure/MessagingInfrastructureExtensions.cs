using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Recorra.BuildingBlocks.Infrastructure.Inbox;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.BuildingBlocks.Messaging.Consuming;

namespace Recorra.BuildingBlocks.Infrastructure;

public static class MessagingInfrastructureExtensions
{
    public static IServiceCollection AddOutboxPublisher<TDbContext>(
        this IServiceCollection services, Action<OutboxOptions>? configure = null)
        where TDbContext : DbContext
    {
        services.Configure(configure ?? (_ => { }));
        services.AddHostedService<OutboxPublisher<TDbContext>>();
        return services;
    }

    /// <summary>Registra DOIS workers por consumidor: o principal e o de retry.</summary>
    public static IServiceCollection AddInboxConsumer<TDbContext>(
        this IServiceCollection services, ConsumerRegistration registration)
        where TDbContext : DbContext
    {
        services.TryAddSingleton<IMessageProcessor, InboxMessageProcessor<TDbContext>>();

        // AddHostedService<T> não registra duas instâncias do mesmo tipo; por isso a fábrica.
        services.AddSingleton<IHostedService>(provider =>
            ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(provider, registration, ConsumerMode.Main));
        services.AddSingleton<IHostedService>(provider =>
            ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(provider, registration, ConsumerMode.Retry));

        return services;
    }
}