using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class DunningProcessRepository(BillingDbContext dbContext) : IDunningProcessRepository
{
    public Task AddAsync(DunningProcess process, CancellationToken cancellationToken)
    {
        dbContext.DunningProcesses.Add(process);
        return Task.CompletedTask;
    }

    public Task<DunningProcess?> GetByInvoiceAsync(InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.DunningProcesses.FirstOrDefaultAsync(process => process.InvoiceId == invoiceId, cancellationToken);

    public async Task<IReadOnlyList<DunningProcess>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.DunningProcesses
            .FromSql($"""
                SELECT *, xmin FROM billing.dunning_processes
                 WHERE status = 'Running' AND next_action_on <= {today}
                 ORDER BY next_action_on, id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}