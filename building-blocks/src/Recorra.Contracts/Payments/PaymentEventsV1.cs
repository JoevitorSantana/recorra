namespace Recorra.Contracts.Payments;

public static class PaymentTopics
{
    public const string Charge = "payments.charge.v1";
    public const string Mandate = "payments.mandate.v1";
}

/// <summary>Cobrança disponível para pagamento: o Notifications (Parte 9) manda o "Pix copia e cola" ao pagador.</summary>
public sealed record ChargeAwaitingPaymentV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid ChargeId,
    Guid InvoiceId,
    Guid SubscriptionId,
    Guid CustomerId,
    int Attempt,
    string Method,
    decimal Amount,
    string Currency,
    DateOnly DueDate,
    string? PixCopyPaste) : IIntegrationEvent;

/// <summary>O dinheiro entrou. O Billing dá baixa na fatura com a PaymentReference (o EndToEndId do Pix).</summary>
public sealed record PaymentSettledV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid ChargeId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int Attempt,
    string Method,
    decimal Amount,
    string Currency,
    string PaymentReference,
    DateTimeOffset SettledAt) : IIntegrationEvent;

public sealed record PaymentFailedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid ChargeId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int Attempt,
    string Method,
    string Reason) : IIntegrationEvent;

public sealed record PaymentRefundedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid ChargeId,
    Guid InvoiceId,
    Guid SubscriptionId,
    string PaymentReference,
    decimal Amount,
    string Currency) : IIntegrationEvent;

public sealed record MandateActivatedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid MandateId,
    Guid SubscriptionId,
    Guid CustomerId,
    decimal MaxAmount,
    string Currency) : IIntegrationEvent;

public sealed record MandateEndedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid MandateId,
    Guid SubscriptionId,
    string Status,
    string Reason) : IIntegrationEvent;