namespace Recorra.Contracts.Subscriptions;

public static class SubscriptionTopics
{
    public const string Subscription = "subscriptions.subscription.v1";
    public const string Customer = "subscriptions.customer.v1";
}

public sealed record SubscriptionCreatedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid SubscriptionId,
    Guid CustomerId,
    Guid PlanId,
    decimal PriceAmount,
    string PriceCurrency,
    string Cycle,
    string Status,
    DateOnly BillingAnchor,
    DateOnly? TrialEndsOn) : IIntegrationEvent;

public sealed record SubscriptionActivatedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId) : IIntegrationEvent;

public sealed record SubscriptionPaymentRegisteredV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;

public sealed record SubscriptionPastDueV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;

public sealed record SubscriptionSuspendedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId) : IIntegrationEvent;

public sealed record SubscriptionReactivatedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, string PreviousStatus) : IIntegrationEvent;

public sealed record SubscriptionCanceledV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, string Reason) : IIntegrationEvent;

public sealed record PaymentReceivedAfterCancellationV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;