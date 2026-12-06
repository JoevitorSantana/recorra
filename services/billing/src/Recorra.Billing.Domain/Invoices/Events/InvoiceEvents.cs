using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Billing.Domain.Invoices.Events;

public sealed record InvoiceIssued(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoicePaid(InvoiceId InvoiceId, int PeriodIndex, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceOverdue(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceVoided(InvoiceId InvoiceId, int PeriodIndex, string Reason, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceMarkedUncollectible(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

/// <summary>Dinheiro recebido para uma fatura anulada: exige estorno.</summary>
public sealed record PaymentReceivedForVoidedInvoice(InvoiceId InvoiceId, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

/// <summary>Segundo pagamento, com outra referência, de uma fatura já paga: exige estorno.</summary>
public sealed record DuplicatePaymentReceived(InvoiceId InvoiceId, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);