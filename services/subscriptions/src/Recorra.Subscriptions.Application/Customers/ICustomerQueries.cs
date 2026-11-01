using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers;

public interface ICustomerQueries
{
    Task<CustomerResponse?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken);
}