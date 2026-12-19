using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.Contracts.Subscriptions;

namespace Recorra.Billing.Infra.Messaging;

public static class BillingConsumers
{
    /// <summary>O Billing escuta o ciclo de vida das assinaturas para manter a agenda.</summary>
    public static readonly ConsumerRegistration SubscriptionEvents = new(
        Name: "billing.subscription-events",
        Topics: [SubscriptionTopics.Subscription],
        RetryTopic: "billing.subscription-events.retry",
        DeadLetterTopic: "billing.subscription-events.dlq",
        RetryDelays: [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)]);
}

public static class DependencyInjection
{
    public static IServiceCollection AddBillingMessaging(
        this IServiceCollection services, Action<KafkaOptions> configureKafka)
    {
        services.AddKafkaMessaging(configureKafka);
        services.AddOutboxPublisher<BillingDbContext>();
        services.AddInboxConsumer<BillingDbContext>(BillingConsumers.SubscriptionEvents);
        return services;
    }
}