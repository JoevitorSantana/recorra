using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Application.Invoices;

public sealed record InvoiceResponse(
    Guid Id,
    Guid SubscriptionId,
    Guid CustomerId,
    int PeriodIndex,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly DueDate,
    decimal Amount,
    string Currency,
    InvoiceStatus Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset? PaidAt,
    string? PaymentReference);