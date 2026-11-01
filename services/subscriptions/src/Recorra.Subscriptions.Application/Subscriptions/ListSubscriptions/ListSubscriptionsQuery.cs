using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;

public sealed record ListSubscriptionsQuery(
    TenantId TenantId,
    SubscriptionStatus? Status = null,
    int Page = 1,
    int PageSize = 20) : IQuery<PagedResult<SubscriptionSummary>>;

public sealed class ListSubscriptionsQueryValidator : AbstractValidator<ListSubscriptionsQuery>
{
    public ListSubscriptionsQueryValidator()
    {
        RuleFor(query => query.TenantId).NotEmpty();
        RuleFor(query => query.Status).IsInEnum();
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PageRequest.MaxPageSize);
    }
}

public sealed class ListSubscriptionsQueryHandler(ISubscriptionQueries subscriptionQueries)
    : IQueryHandler<ListSubscriptionsQuery, PagedResult<SubscriptionSummary>>
{
    public async Task<Result<PagedResult<SubscriptionSummary>>> Handle(
        ListSubscriptionsQuery query, CancellationToken cancellationToken)
    {
        var page = new PageRequest(query.Page, query.PageSize);

        return await subscriptionQueries.ListAsync(query.TenantId, query.Status, page, cancellationToken);
    }
}
