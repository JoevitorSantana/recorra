using FluentValidation;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices.IssueDueInvoices;

/// <summary>Processa UM lote. Devolve quantas agendas foram processadas (0 = não há mais trabalho).</summary>
public sealed record IssueDueInvoicesCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class IssueDueInvoicesCommandValidator : AbstractValidator<IssueDueInvoicesCommand>
{
    public const int MaxBatchSize = 1000;

    public IssueDueInvoicesCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, MaxBatchSize);
}

public sealed class IssueDueInvoicesCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    IInvoiceRepository invoiceRepository,
    TimeProvider timeProvider) : ICommandHandler<IssueDueInvoicesCommand, int>
{
    public async Task<Result<int>> Handle(IssueDueInvoicesCommand command, CancellationToken cancellationToken)
    {
        var schedules = await scheduleRepository.ClaimDueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        if (schedules.Count == 0)
            return 0;

        // Defesa em profundidade: no caminho normal, nenhum destes períodos tem fatura
        // (a agenda avança na mesma transação). Se tiver (correção manual, bug), só avançamos.
        var alreadyIssued = await invoiceRepository.GetIssuedPeriodsAsync(
            schedules.Select(schedule => schedule.Id).ToList(), cancellationToken);

        var now = timeProvider.GetUtcNow();

        foreach (var schedule in schedules)
        {
            var period = schedule.NextPeriod();

            if (!alreadyIssued.Contains(new IssuedPeriod(schedule.Id, period.Index)))
            {
                var invoice = Invoice.Issue(
                    schedule.TenantId, schedule.Id, schedule.CustomerId, period, schedule.Price, now);

                await invoiceRepository.AddAsync(invoice, cancellationToken);
            }

            schedule.Advance();
        }

        // Agendas processadas, e não faturas emitidas: o laço do job para quando isto for 0.
        return schedules.Count;
    }
}