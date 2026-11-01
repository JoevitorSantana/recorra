using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Plans;
public interface IPlanRepository
{
    Task AddAsync(Plan plan, CancellationToken cancellationToken);

    Task<Plan?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken);
}
