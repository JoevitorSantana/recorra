using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Infra.Data.Queries;

internal sealed class InvoiceQueries(BillingDbContext dbContext) : IInvoiceQueries
{
    /// <summary>Uma projeção, duas consultas: escrita uma vez como expressão.</summary>
    private static readonly Expression<Func<Invoice, InvoiceResponse>> ToResponse = invoice => new InvoiceResponse(
        invoice.Id.Value,
        invoice.SubscriptionId.Value,
        invoice.CustomerId.Value,
        invoice.PeriodIndex,
        invoice.PeriodStart,
        invoice.PeriodEnd,
        invoice.DueDate,
        invoice.Total.Amount,
        invoice.Total.Currency,
        invoice.Status,
        invoice.IssuedAt,
        invoice.PaidAt,
        invoice.PaymentReference);

    public Task<InvoiceResponse?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId && invoice.Id == invoiceId)
            .Select(ToResponse)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<InvoiceResponse>> ListBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);

        var invoices = dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId && invoice.SubscriptionId == subscriptionId);

        var totalItems = await invoices.LongCountAsync(cancellationToken);

        var items = await invoices
            .OrderByDescending(invoice => invoice.PeriodIndex)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(ToResponse)
            .ToListAsync(cancellationToken);

        return new PagedResult<InvoiceResponse>(items, page.Page, page.PageSize, totalItems);
    }
}