using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class InvoiceRepository(BillingDbContext dbContext) : IInvoiceRepository
{
    public Task AddAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        dbContext.Invoices.Add(invoice);
        return Task.CompletedTask;
    }

    public Task<Invoice?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.Invoices.FirstOrDefaultAsync(
            invoice => invoice.TenantId == tenantId && invoice.Id == invoiceId, cancellationToken);

    public async Task<IReadOnlyList<Invoice>> ListOpenBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId
                && invoice.SubscriptionId == subscriptionId
                && invoice.Status == InvoiceStatus.Open)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<IssuedPeriod>> GetIssuedPeriodsAsync(
        IReadOnlyCollection<SubscriptionId> subscriptionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionIds);

        var ids = subscriptionIds.Select(id => id.Value).Distinct().ToArray();
        if (ids.Length == 0)
            return new HashSet<IssuedPeriod>();

        // Um array de Guid vira um parâmetro uuid[]: "= ANY(@p0)" busca o lote inteiro numa ida ao banco.
        var rows = await dbContext.Invoices
            .FromSql($"SELECT *, xmin FROM billing.invoices WHERE subscription_id = ANY({ids})")
            .AsNoTracking()
            .Select(invoice => new { invoice.SubscriptionId, invoice.PeriodIndex })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new IssuedPeriod(row.SubscriptionId, row.PeriodIndex)).ToHashSet();
    }

    public async Task<IReadOnlyList<Invoice>> ClaimOverdueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.Invoices
            .FromSql($"""
                SELECT *, xmin FROM billing.invoices
                 WHERE status = 'Open' AND due_date < {today}
                 ORDER BY due_date, id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}