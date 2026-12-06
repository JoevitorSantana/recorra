namespace Recorra.Contracts.Billing;

public static class BillingTopics
{
    public const string Invoice = "billing.invoice.v1";
}

/// <summary>Fatura emitida: o Payments (Parte 7) cria a cobrança; o Notifications avisa o pagador.</summary>
public sealed record InvoiceIssuedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    Guid CustomerId,
    int PeriodIndex,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly DueDate,
    decimal Amount,
    string Currency) : IIntegrationEvent;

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

public sealed record InvoiceVoidedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex,
    string Reason) : IIntegrationEvent;

/// <summary>A régua de cobrança desistiu: o Subscriptions suspende a assinatura.</summary>
public sealed record InvoiceUncollectibleV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex) : IIntegrationEvent;

/// <summary>Pedido da régua para o Payments tentar cobrar de novo (Parte 7).</summary>
public sealed record InvoiceChargeRetryRequestedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int Attempt) : IIntegrationEvent;

/// <summary>Dinheiro recebido que não deveria ter sido: fatura anulada ou paga em duplicidade.</summary>
public sealed record InvoiceRefundRequiredV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    string PaymentReference,
    string Reason) : IIntegrationEvent;