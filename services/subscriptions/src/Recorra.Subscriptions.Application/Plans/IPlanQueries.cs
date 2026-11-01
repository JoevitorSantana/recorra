using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

public interface IPlanQueries
{
    Task<PlanResponse?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken);
}