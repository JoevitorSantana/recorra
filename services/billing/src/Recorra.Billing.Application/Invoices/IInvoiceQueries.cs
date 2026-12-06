using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices;

public interface IInvoiceQueries
{
    Task<InvoiceResponse?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken);

    Task<PagedResult<InvoiceResponse>> ListBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, PageRequest page, CancellationToken cancellationToken);
}