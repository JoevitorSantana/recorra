using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class CustomerRepository(SubscriptionsDbContext dbContext) : ICustomerRepository
{
    public Task AddAsync(Customer customer, CancellationToken cancellationToken)
    {
        dbContext.Customers.Add(customer);
        return Task.CompletedTask;
    }

    public Task<Customer?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken) =>
        dbContext.Customers.FirstOrDefaultAsync(
            customer => customer.TenantId == tenantId && customer.Id == customerId, cancellationToken);

    public Task<bool> ExistsWithDocumentAsync(TenantId tenantId, Document document, CancellationToken cancellationToken) =>
        dbContext.Customers.AnyAsync(
            customer => customer.TenantId == tenantId && customer.Document == document, cancellationToken);
}