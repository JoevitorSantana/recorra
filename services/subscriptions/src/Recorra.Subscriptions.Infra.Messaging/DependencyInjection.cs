using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.Contracts.Billing;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Messaging;

public static class SubscriptionsConsumers
{
    public static readonly ConsumerRegistration BillingInvoices = new(
        Name: "subscriptions.billing-invoices",
        Topics: [BillingTopics.Invoice],
        RetryTopic: "subscriptions.billing-invoices.retry",
        DeadLetterTopic: "subscriptions.billing-invoices.dlq",
        RetryDelays: [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)]);
}

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsMessaging(
        this IServiceCollection services, Action<KafkaOptions> configureKafka)
    {
        services.AddKafkaMessaging(configureKafka);
        services.AddOutboxPublisher<SubscriptionsDbContext>();
        services.AddInboxConsumer<SubscriptionsDbContext>(SubscriptionsConsumers.BillingInvoices);
        return services;
    }
}