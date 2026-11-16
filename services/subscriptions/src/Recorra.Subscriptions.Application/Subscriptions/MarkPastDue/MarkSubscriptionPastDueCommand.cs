using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.MarkPastDue;

public sealed record MarkSubscriptionPastDueCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class MarkSubscriptionPastDueCommandValidator : AbstractValidator<MarkSubscriptionPastDueCommand>
{
    public MarkSubscriptionPastDueCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class MarkSubscriptionPastDueCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<MarkSubscriptionPastDueCommand>
{
    public async Task<Result> Handle(MarkSubscriptionPastDueCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Ignora vencimento de período já pago (corrida tratada no domínio, Parte 1).
        subscription.MarkPastDue(command.PeriodIndex, timeProvider.GetUtcNow());

        return Result.Success();
    }
}