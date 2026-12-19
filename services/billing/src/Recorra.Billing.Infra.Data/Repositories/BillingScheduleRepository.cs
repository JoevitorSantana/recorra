using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class BillingScheduleRepository(BillingDbContext dbContext) : IBillingScheduleRepository
{
    public Task AddAsync(BillingSchedule schedule, CancellationToken cancellationToken)
    {
        dbContext.Schedules.Add(schedule);
        return Task.CompletedTask;
    }

    public Task<BillingSchedule?> GetAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Schedules.FirstOrDefaultAsync(
            schedule => schedule.TenantId == tenantId && schedule.Id == subscriptionId, cancellationToken);

    public Task<bool> ExistsAsync(SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Schedules.AnyAsync(schedule => schedule.Id == subscriptionId, cancellationToken);

    public async Task<IReadOnlyList<BillingSchedule>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.Schedules
            .FromSql($"""
                SELECT *, xmin FROM billing.billing_schedules
                 WHERE status = 'Active' AND next_invoice_on <= {today}
                 ORDER BY next_invoice_on, subscription_id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}