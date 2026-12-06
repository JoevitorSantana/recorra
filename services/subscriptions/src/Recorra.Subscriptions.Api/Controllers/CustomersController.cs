using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.BuildingBlocks.Api.Controllers;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Customers.GetCustomer;
using Recorra.Subscriptions.Application.Customers.RegisterCustomer;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/customers")]
public sealed class CustomersController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(RegisterCustomerRequest request, CancellationToken cancellationToken)
    {
        var command = new RegisterCustomerCommand(
            currentTenant.TenantId, request.Name, request.Document, request.Email);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, customer =>
            CreatedAtAction(nameof(GetById), new { customerId = customer.Id }, customer));
    }

    [HttpGet("{customerId:guid}")]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid customerId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetCustomerQuery(currentTenant.TenantId, new CustomerId(customerId)), cancellationToken);

        return ToActionResult(result, customer => Ok(customer));
    }
}