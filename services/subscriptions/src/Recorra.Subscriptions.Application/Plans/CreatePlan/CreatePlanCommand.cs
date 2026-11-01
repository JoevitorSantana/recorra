using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.CreatePlan;

public sealed record CreatePlanCommand(
    TenantId TenantId,
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays) : ICommand<PlanResponse>;

public sealed class CreatePlanCommandValidator : AbstractValidator<CreatePlanCommand>
{
    public CreatePlanCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();

        RuleFor(command => command.Name)
            .NotEmpty()
            .MinimumLength(Plan.NameMinLength)
            .MaximumLength(Plan.NameMaxLength);

        RuleFor(command => command.Price)
            .GreaterThan(0)
            .PrecisionScale(12, 2, ignoreTrailingZeros: true);

        RuleFor(command => command.Currency)
            .NotEmpty()
            .Matches("^[A-Z]{3}$").WithMessage("Use um código de moeda ISO 4217, como BRL.");

        RuleFor(command => command.Cycle).IsInEnum();

        RuleFor(command => command.TrialDays).InclusiveBetween(0, Plan.MaxTrialDays);
    }
}