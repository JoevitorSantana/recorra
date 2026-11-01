using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers.GetCustomer;

public sealed record GetCustomerQuery(TenantId TenantId, CustomerId CustomerId) : IQuery<CustomerResponse>;

public sealed class GetCustomerQueryHandler(ICustomerQueries customerQueries)
    : IQueryHandler<GetCustomerQuery, CustomerResponse>
{
    public async Task<Result<CustomerResponse>> Handle(GetCustomerQuery query, CancellationToken cancellationToken)
    {
        var customer = await customerQueries.GetByIdAsync(query.TenantId, query.CustomerId, cancellationToken);

        return customer is null ? CustomerErrors.NotFound(query.CustomerId) : customer;
    }
}