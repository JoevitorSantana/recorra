using FluentValidation;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices.MarkOverdueInvoices;

public sealed record MarkOverdueInvoicesCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class MarkOverdueInvoicesCommandValidator : AbstractValidator<MarkOverdueInvoicesCommand>
{
    public MarkOverdueInvoicesCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, IssueDueInvoicesCommandValidator.MaxBatchSize);
}

public sealed class MarkOverdueInvoicesCommandHandler(
    IInvoiceRepository invoiceRepository,
    IDunningProcessRepository dunningRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<MarkOverdueInvoicesCommand, int>
{
    public async Task<Result<int>> Handle(MarkOverdueInvoicesCommand command, CancellationToken cancellationToken)
    {
        var invoices = await invoiceRepository.ClaimOverdueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        var now = timeProvider.GetUtcNow();

        foreach (var invoice in invoices)
        {
            invoice.MarkOverdue(command.BusinessDate, now);

            // A saga começa aqui: um processo de régua por fatura vencida (índice único no banco).
            var process = DunningProcess.Start(
                invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, policies.Dunning, now);

            await dunningRepository.AddAsync(process, cancellationToken);
        }

        return invoices.Count;
    }
}