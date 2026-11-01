using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class PlanRepository(SubscriptionsDbContext dbContext) : IPlanRepository
{
    public Task AddAsync(Plan plan, CancellationToken cancellationToken)
    {
        dbContext.Plans.Add(plan);
        return Task.CompletedTask;
    }

    public Task<Plan?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken) =>
        dbContext.Plans.FirstOrDefaultAsync(
            plan => plan.TenantId == tenantId && plan.Id == planId, cancellationToken);
}