using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Subscriptions.Application.Plans.GetPlan;

public sealed class GetPlanQueryHandler(IPlanQueries planQueries) 
    : IQueryHandler<GetPlanQuery, PlanResponse>
{
    public async Task<Result<PlanResponse>> Handle(GetPlanQuery query, CancellationToken cancellationToken)
    {
        var plan = await planQueries.GetByIdAsync(query.TenantId, query.PlanId, cancellationToken);

        return plan is null ? PlanErrors.NotFound(query.PlanId) : plan;
    }
}