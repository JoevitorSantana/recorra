using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.BuildingBlocks.Api.Controllers;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;
using Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;
using Recorra.Subscriptions.Application.Subscriptions.GetSubscription;
using Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/subscriptions")]
public sealed class SubscriptionsController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<SubscriptionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateSubscriptionRequest request, CancellationToken cancellationToken)
    {
        var command = new CreateSubscriptionCommand(
            currentTenant.TenantId,
            new CustomerId(request.CustomerId),
            new PlanId(request.PlanId),
            request.StartDate);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, subscription =>
            CreatedAtAction(nameof(GetById), new { subscriptionId = subscription.Id }, subscription));
    }

    [HttpGet("{subscriptionId:guid}")]
    [ProducesResponseType<SubscriptionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid subscriptionId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetSubscriptionQuery(currentTenant.TenantId, new SubscriptionId(subscriptionId)), cancellationToken);

        return ToActionResult(result, subscription => Ok(subscription));
    }

    [HttpGet]
    [ProducesResponseType<PagedResult<SubscriptionSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] SubscriptionStatus? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(
            new ListSubscriptionsQuery(currentTenant.TenantId, status, page, pageSize), cancellationToken);

        return ToActionResult(result, subscriptions => Ok(subscriptions));
    }

    [HttpPost("{subscriptionId:guid}/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(
        Guid subscriptionId, CancelSubscriptionRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new CancelSubscriptionCommand(currentTenant.TenantId, new SubscriptionId(subscriptionId), request.Reason),
            cancellationToken);

        return ToActionResult(result);
    }
}