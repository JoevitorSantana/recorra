using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.RegisterPayment;

public sealed record RegisterSubscriptionPaymentCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class RegisterSubscriptionPaymentCommandValidator : AbstractValidator<RegisterSubscriptionPaymentCommand>
{
    public RegisterSubscriptionPaymentCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class RegisterSubscriptionPaymentCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<RegisterSubscriptionPaymentCommand>
{
    public async Task<Result> Handle(RegisterSubscriptionPaymentCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Idempotente e tolerante à ordem (Parte 1).
        subscription.RegisterPayment(command.PeriodIndex, timeProvider.GetUtcNow());

        return Result.Success();
    }
}