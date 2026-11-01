using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;
public interface ISubscriptionQueries
{
    Task<SubscriptionResponse?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    Task<PagedResult<SubscriptionSummary>> ListAsync(
        TenantId tenantId, SubscriptionStatus? status, PageRequest page, CancellationToken cancellationToken);
}