using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Billing.Domain.Invoices;

public sealed class InvalidInvoiceTransitionException(InvoiceStatus from, InvoiceStatus to)
    : DomainException($"Não é possível mudar uma fatura de {from} para {to}.")
{
    public InvoiceStatus From { get; } = from;

    public InvoiceStatus To { get; } = to;
}