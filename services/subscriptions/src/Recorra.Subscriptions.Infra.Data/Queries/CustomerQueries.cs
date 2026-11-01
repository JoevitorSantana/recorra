using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class CustomerQueries(SubscriptionsDbContext dbContext) : ICustomerQueries
{
    public Task<CustomerResponse?> GetByIdAsync(
        TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.Id == customerId)
            .Select(customer => new CustomerResponse(
                customer.Id.Value,
                customer.Name,
                customer.Document.Formatted,     // avaliado em memória, na projeção final
                customer.Document.Type,
                customer.Email.Value,
                customer.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
}