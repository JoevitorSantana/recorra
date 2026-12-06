using FluentValidation;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Schedules.CreateBillingSchedule;

/// <summary>Dados primitivos, como chegam no contrato: a conversão para o domínio acontece aqui.</summary>
public sealed record CreateBillingScheduleCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    CustomerId CustomerId,
    decimal PriceAmount,
    string PriceCurrency,
    string Cycle,
    DateOnly BillingAnchor) : ICommand;

public sealed class CreateBillingScheduleCommandValidator : AbstractValidator<CreateBillingScheduleCommand>
{
    public CreateBillingScheduleCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.PriceAmount).GreaterThanOrEqualTo(0);
        RuleFor(command => command.PriceCurrency).NotEmpty().Length(3);
        RuleFor(command => command.Cycle)
            .Must(BeAKnownCycle)
            .WithMessage("Ciclo de cobrança desconhecido: '{PropertyValue}'.");
    }

    private static bool BeAKnownCycle(string cycle) =>
        Enum.TryParse<BillingCycle>(cycle, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed);
}

public sealed class CreateBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<CreateBillingScheduleCommand>
{
    public async Task<Result> Handle(CreateBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        // Idempotente: o Inbox já descarta a mesma mensagem, mas o mesmo FATO pode chegar
        // com outro event-id (alguém reprocessando a DLQ na mão, por exemplo).
        if (await scheduleRepository.ExistsAsync(command.SubscriptionId, cancellationToken))
            return Result.Success();

        var schedule = BillingSchedule.Create(
            command.SubscriptionId,
            command.TenantId,
            command.CustomerId,
            Money.Of(command.PriceAmount, command.PriceCurrency),
            Enum.Parse<BillingCycle>(command.Cycle),
            command.BillingAnchor,
            policies.InvoiceLeadDays,
            timeProvider.GetUtcNow());

        await scheduleRepository.AddAsync(schedule, cancellationToken);
        return Result.Success();
    }
}