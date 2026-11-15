namespace Recorra.Contracts.Billing;

public static class BillingTopics
{
    public const string Invoice = "billing.invoice.v1";
}

public sealed record InvoicePaidV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex,
    decimal Amount,
    string Currency) : IIntegrationEvent;

public sealed record InvoiceOverdueV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex) : IIntegrationEvent;