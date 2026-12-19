using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.SuspendForNonPayment;

public sealed record SuspendSubscriptionForNonPaymentCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class SuspendSubscriptionForNonPaymentCommandValidator
    : AbstractValidator<SuspendSubscriptionForNonPaymentCommand>
{
    public SuspendSubscriptionForNonPaymentCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class SuspendSubscriptionForNonPaymentCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<SuspendSubscriptionForNonPaymentCommand>
{
    public async Task<Result> Handle(SuspendSubscriptionForNonPaymentCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        subscription.SuspendForNonPayment(command.PeriodIndex, timeProvider.GetUtcNow());
        return Result.Success();
    }
}