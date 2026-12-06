using FluentValidation;
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.ListInvoices;

public sealed record ListInvoicesQuery(TenantId TenantId, SubscriptionId SubscriptionId, int Page, int PageSize)
    : IQuery<PagedResult<InvoiceResponse>>;

public sealed class ListInvoicesQueryValidator : AbstractValidator<ListInvoicesQuery>
{
    public ListInvoicesQueryValidator()
    {
        RuleFor(query => query.SubscriptionId).NotEmpty();
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PageRequest.MaxPageSize);
    }
}

public sealed class ListInvoicesQueryHandler(IInvoiceQueries invoiceQueries)
    : IQueryHandler<ListInvoicesQuery, PagedResult<InvoiceResponse>>
{
    public async Task<Result<PagedResult<InvoiceResponse>>> Handle(ListInvoicesQuery query, CancellationToken cancellationToken) =>
        await invoiceQueries.ListBySubscriptionAsync(
            query.TenantId, query.SubscriptionId, new PageRequest(query.Page, query.PageSize), cancellationToken);
}