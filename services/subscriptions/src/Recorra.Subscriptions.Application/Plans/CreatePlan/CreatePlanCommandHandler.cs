using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.CreatePlan;

public sealed class CreatePlanCommandHandler(IPlanRepository planRepository, TimeProvider timeProvider)
    : ICommandHandler<CreatePlanCommand, PlanResponse>
{
    public async Task<Result<PlanResponse>> Handle(CreatePlanCommand command, CancellationToken cancellationToken)
    {
        var plan = Plan.Create(
            command.TenantId,
            command.Name,
            Money.Of(command.Price, command.Currency),
            command.Cycle,
            command.TrialDays,
            timeProvider.GetUtcNow());

        await planRepository.AddAsync(plan, cancellationToken);

        // Sem commit aqui: o UnitOfWorkBehavior cuida disso.
        return PlanResponse.FromDomain(plan);
    }
}