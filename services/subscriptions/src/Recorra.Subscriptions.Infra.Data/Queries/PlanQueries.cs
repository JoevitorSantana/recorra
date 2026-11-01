using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class PlanQueries(SubscriptionsDbContext dbContext) : IPlanQueries
{
    public Task<PlanResponse?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken) =>
        dbContext.Plans
            .AsNoTracking()
            .Where(plan => plan.TenantId == tenantId && plan.Id == planId)
            .Select(plan => new PlanResponse(
                plan.Id.Value,
                plan.Name,
                plan.Price.Amount,
                plan.Price.Currency,
                plan.Cycle,
                plan.TrialDays,
                plan.IsActive,
                plan.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
}