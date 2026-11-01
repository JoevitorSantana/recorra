using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.GetSubscription;
public sealed record GetSubscriptionQuery(TenantId TenantId, SubscriptionId SubscriptionId)
    : IQuery<SubscriptionResponse>;

public sealed class GetSubscriptionQueryHandler(ISubscriptionQueries subscriptionQueries)
    : IQueryHandler<GetSubscriptionQuery, SubscriptionResponse>
{
    public async Task<Result<SubscriptionResponse>> Handle(GetSubscriptionQuery query, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionQueries.GetByIdAsync(
            query.TenantId, query.SubscriptionId, cancellationToken);

        return subscription is null ? SubscriptionErrors.NotFound(query.SubscriptionId) : subscription;
    }
}
