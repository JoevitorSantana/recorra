using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class SubscriptionQueries(SubscriptionsDbContext dbContext) : ISubscriptionQueries
{
    public Task<SubscriptionResponse?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Subscriptions
            .AsNoTracking()
            .Where(subscription => subscription.TenantId == tenantId && subscription.Id == subscriptionId)
            .Select(subscription => new SubscriptionResponse(
                subscription.Id.Value,
                subscription.CustomerId.Value,
                subscription.PlanId.Value,
                subscription.Status,
                subscription.Price.Amount,
                subscription.Price.Currency,
                subscription.Cycle,
                subscription.StartDate,
                subscription.TrialEndsOn,
                subscription.BillingAnchor,
                subscription.LastPaidPeriodIndex,
                subscription.CanceledAt,
                subscription.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<SubscriptionSummary>> ListAsync(
        TenantId tenantId, SubscriptionStatus? status, PageRequest page, CancellationToken cancellationToken)
    {
        var subscriptions = dbContext.Subscriptions
            .AsNoTracking()
            .Where(subscription => subscription.TenantId == tenantId);

        // Filtro opcional montado em código: o SQL só tem a condição quando ela existe.
        if (status is not null)
            subscriptions = subscriptions.Where(subscription => subscription.Status == status.Value);

        var totalItems = await subscriptions.LongCountAsync(cancellationToken);

        var items = await (
                from subscription in subscriptions
                join customer in dbContext.Customers on subscription.CustomerId equals customer.Id
                join plan in dbContext.Plans on subscription.PlanId equals plan.Id
                orderby subscription.CreatedAt descending, subscription.Id
                select new SubscriptionSummary(
                    subscription.Id.Value,
                    customer.Id.Value,
                    customer.Name,
                    plan.Id.Value,
                    plan.Name,
                    subscription.Status,
                    subscription.Price.Amount,
                    subscription.Price.Currency,
                    subscription.CreatedAt))
            .Skip(page.Skip)
            .Take(page.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<SubscriptionSummary>(items, page.Page, page.PageSize, totalItems);
    }
}