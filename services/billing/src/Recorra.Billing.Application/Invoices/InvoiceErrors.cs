using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices;

public static class InvoiceErrors
{
    public static Error NotFound(InvoiceId invoiceId) =>
        Error.NotFound("invoice_not_found", $"Fatura {invoiceId} não encontrada.");
}