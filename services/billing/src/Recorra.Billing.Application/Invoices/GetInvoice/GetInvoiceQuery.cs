using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.GetInvoice;

public sealed record GetInvoiceQuery(TenantId TenantId, InvoiceId InvoiceId) : IQuery<InvoiceResponse>;

public sealed class GetInvoiceQueryHandler(IInvoiceQueries invoiceQueries) : IQueryHandler<GetInvoiceQuery, InvoiceResponse>
{
    public async Task<Result<InvoiceResponse>> Handle(GetInvoiceQuery query, CancellationToken cancellationToken)
    {
        var invoice = await invoiceQueries.GetByIdAsync(query.TenantId, query.InvoiceId, cancellationToken);
        if (invoice is null)
            return InvoiceErrors.NotFound(query.InvoiceId);

        return invoice;
    }
}