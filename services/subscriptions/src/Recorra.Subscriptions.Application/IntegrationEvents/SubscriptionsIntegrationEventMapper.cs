using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts.Subscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Customers.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions.Events;

namespace Recorra.Subscriptions.Application.IntegrationEvents;

/// <summary>
/// Published Language do Subscriptions: quais fatos saem do serviço e em que formato.
/// O EventId do evento de domínio é preservado, o que permite rastrear e deduplicar.
/// </summary>
public sealed class SubscriptionsIntegrationEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent) =>
        (aggregate, domainEvent) switch
        {
            (Subscription s, SubscriptionCreated e) => [Publish(s, new SubscriptionCreatedV1(
                e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.CustomerId.Value, e.PlanId.Value,
                e.Price.Amount, e.Price.Currency, e.Cycle.ToString(), e.Status.ToString(),
                e.BillingAnchor, e.TrialEndsOn))],

            (Subscription s, SubscriptionActivated e) =>
                [Publish(s, new SubscriptionActivatedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value))],

            (Subscription s, SubscriptionPaymentRegistered e) =>
                [Publish(s, new SubscriptionPaymentRegisteredV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Subscription s, SubscriptionPastDue e) =>
                [Publish(s, new SubscriptionPastDueV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Subscription s, SubscriptionSuspended e) =>
                [Publish(s, new SubscriptionSuspendedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value))],

            (Subscription s, SubscriptionReactivated e) =>
                [Publish(s, new SubscriptionReactivatedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PreviousStatus.ToString()))],

            (Subscription s, SubscriptionCanceled e) =>
                [Publish(s, new SubscriptionCanceledV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.Reason))],

            (Subscription s, PaymentReceivedAfterCancellation e) =>
                [Publish(s, new PaymentReceivedAfterCancellationV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Customer c, CustomerRegistered e) => [new OutgoingIntegrationEvent(
                SubscriptionTopics.Customer,
                c.Id.ToString(),
                new CustomerRegisteredV1(e.EventId, e.OccurredAt, c.TenantId.Value, c.Id.Value, e.Name, e.Email.Value))],

            // Eventos internos (PlanCreated, PlanPriceChanged, CustomerContactUpdated...) não saem do serviço.
            _ => [],
        };

    /// <summary>Chave = Id da assinatura: todos os eventos dela na mesma partição, em ordem.</summary>
    private static OutgoingIntegrationEvent Publish(Subscription subscription, Contracts.IIntegrationEvent integrationEvent) =>
        new(SubscriptionTopics.Subscription, subscription.Id.ToString(), integrationEvent);
}