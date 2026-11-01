using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.DeactivatePlan;

public sealed class DeactivatePlanCommandHandler(IPlanRepository planRepository, TimeProvider timeProvider)
    : ICommandHandler<DeactivatePlanCommand>
{
    public async Task<Result> Handle(DeactivatePlanCommand command, CancellationToken cancellationToken)
    {
        var plan = await planRepository.GetByIdAsync(command.TenantId, command.PlanId, cancellationToken);
        if (plan is null)
            return PlanErrors.NotFound(command.PlanId);

        plan.Deactivate(timeProvider.GetUtcNow());

        return Result.Success();
    }
}