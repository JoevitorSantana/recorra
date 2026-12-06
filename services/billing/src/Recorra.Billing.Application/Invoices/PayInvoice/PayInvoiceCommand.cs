using FluentValidation;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.PayInvoice;

/// <param name="PaymentReference">
/// Identificador do pagamento no meio de pagamento (no Pix, o EndToEndId). É a chave de idempotência
/// natural: a mesma referência duas vezes é o mesmo pagamento.
/// </param>
public sealed record PayInvoiceCommand(TenantId TenantId, InvoiceId InvoiceId, string PaymentReference) : ICommand;

public sealed class PayInvoiceCommandValidator : AbstractValidator<PayInvoiceCommand>
{
    public PayInvoiceCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.InvoiceId).NotEmpty();
        RuleFor(command => command.PaymentReference).NotEmpty().MaximumLength(Invoice.PaymentReferenceMaxLength);
    }
}

public sealed class PayInvoiceCommandHandler(
    IInvoiceRepository invoiceRepository,
    IDunningProcessRepository dunningRepository,
    TimeProvider timeProvider) : ICommandHandler<PayInvoiceCommand>
{
    public async Task<Result> Handle(PayInvoiceCommand command, CancellationToken cancellationToken)
    {
        var invoice = await invoiceRepository.GetByIdAsync(command.TenantId, command.InvoiceId, cancellationToken);
        if (invoice is null)
            return InvoiceErrors.NotFound(command.InvoiceId);

        var now = timeProvider.GetUtcNow();
        invoice.MarkPaid(command.PaymentReference, now);

        // Pago durante a régua: ela para. Sem isto, o cliente receberia uma retentativa de cobrança já paga.
        if (invoice.Status == InvoiceStatus.Paid)
        {
            var process = await dunningRepository.GetByInvoiceAsync(invoice.Id, cancellationToken);
            process?.Resolve(now);
        }

        return Result.Success();
    }
}