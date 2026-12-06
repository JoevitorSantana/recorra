using FluentValidation;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Dunning.AdvanceDunning;

public sealed record AdvanceDunningCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class AdvanceDunningCommandValidator : AbstractValidator<AdvanceDunningCommand>
{
    public AdvanceDunningCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, IssueDueInvoicesCommandValidator.MaxBatchSize);
}

public sealed class AdvanceDunningCommandHandler(
    IDunningProcessRepository dunningRepository,
    IInvoiceRepository invoiceRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<AdvanceDunningCommand, int>
{
    public async Task<Result<int>> Handle(AdvanceDunningCommand command, CancellationToken cancellationToken)
    {
        var processes = await dunningRepository.ClaimDueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        var now = timeProvider.GetUtcNow();

        foreach (var process in processes)
        {
            // RetryCharge: o evento DunningRetryRequested vai pelo Outbox até o Payments.
            var action = process.ExecuteNextStep(policies.Dunning, command.BusinessDate, now);

            if (action == DunningAction.GiveUp)
            {
                var invoice = await invoiceRepository.GetByIdAsync(process.TenantId, process.InvoiceId, cancellationToken)
                    ?? throw new InvalidOperationException($"A régua {process.Id} aponta para a fatura {process.InvoiceId}, que não existe.");

                invoice.MarkUncollectible(now);
            }
        }

        return processes.Count;
    }
}