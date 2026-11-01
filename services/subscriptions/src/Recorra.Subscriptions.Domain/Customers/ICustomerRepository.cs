using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Customers;
public interface ICustomerRepository
{
    Task AddAsync(Customer customer, CancellationToken cancellationToken);

    Task<Customer?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken);

    Task<bool> ExistsWithDocumentAsync(TenantId tenantId, Document document, CancellationToken cancellationToken);
}