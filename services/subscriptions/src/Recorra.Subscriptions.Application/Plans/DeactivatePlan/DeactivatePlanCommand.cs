using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.DeactivatePlan;
public sealed record DeactivatePlanCommand(TenantId TenantId, PlanId PlanId) : ICommand;

public sealed class DeactivatePlanCommandValidator : AbstractValidator<DeactivatePlanCommand>
{
    public DeactivatePlanCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.PlanId).NotEmpty();
    }
}
