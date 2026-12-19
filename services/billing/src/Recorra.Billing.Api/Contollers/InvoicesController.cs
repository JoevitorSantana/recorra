using Microsoft.AspNetCore.Mvc;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Application.Invoices.GetInvoice;
using Recorra.Billing.Application.Invoices.ListInvoices;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Api.Controllers;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;

namespace Recorra.Billing.Api.Controllers;

public sealed record RegisterPaymentRequest(string PaymentReference);

[Route("v1/invoices")]
public sealed class InvoicesController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpGet("{invoiceId:guid}")]
    [ProducesResponseType<InvoiceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid invoiceId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetInvoiceQuery(currentTenant.TenantId, new InvoiceId(invoiceId)), cancellationToken);

        return ToActionResult(result, invoice => Ok(invoice));
    }

    [HttpGet]
    [ProducesResponseType<PagedResult<InvoiceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] Guid subscriptionId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(
            new ListInvoicesQuery(currentTenant.TenantId, new SubscriptionId(subscriptionId), page, pageSize),
            cancellationToken);

        return ToActionResult(result, invoices => Ok(invoices));
    }

    /// <summary>Baixa manual. Repetir com a mesma referência não faz nada (idempotência natural).</summary>
    [HttpPost("{invoiceId:guid}/payments")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterPayment(
        Guid invoiceId, RegisterPaymentRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new PayInvoiceCommand(currentTenant.TenantId, new InvoiceId(invoiceId), request.PaymentReference),
            cancellationToken);

        return ToActionResult(result);
    }
}