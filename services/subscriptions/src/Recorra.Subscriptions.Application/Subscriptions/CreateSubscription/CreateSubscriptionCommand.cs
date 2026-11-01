using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;

/// <param name="StartDate">Opcional: quando ausente, a assinatura começa hoje (fuso de negócio).</param>
public sealed record CreateSubscriptionCommand(
    TenantId TenantId,
    CustomerId CustomerId,
    PlanId PlanId,
    DateOnly? StartDate = null) : ICommand<SubscriptionResponse>;

public sealed class CreateSubscriptionCommandValidator : AbstractValidator<CreateSubscriptionCommand>
{
    public const int MaxDaysInFuture = 90;

    // Validadores também recebem dependências por injeção: aqui, o relógio.
    public CreateSubscriptionCommandValidator(TimeProvider timeProvider)
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.PlanId).NotEmpty();

        RuleFor(command => command.StartDate)
            .Must(startDate => IsWithinAllowedWindow(startDate, timeProvider.GetBusinessToday()))
            .WithMessage($"A data de início deve estar entre hoje e {MaxDaysInFuture} dias no futuro.");
    }

    private static bool IsWithinAllowedWindow(DateOnly? startDate, DateOnly today) =>
        startDate is null || (startDate >= today && startDate <= today.AddDays(MaxDaysInFuture));
}