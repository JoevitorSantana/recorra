using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class SubscriptionRepository(SubscriptionsDbContext dbContext) : ISubscriptionRepository
{
    public Task AddAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        dbContext.Subscriptions.Add(subscription);
        return Task.CompletedTask;
    }

    public Task<Subscription?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Subscriptions.FirstOrDefaultAsync(
            subscription => subscription.TenantId == tenantId && subscription.Id == subscriptionId,
            cancellationToken);
}