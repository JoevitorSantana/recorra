using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.BuildingBlocks.Api.Controllers;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Plans.CreatePlan;
using Recorra.Subscriptions.Application.Plans.DeactivatePlan;
using Recorra.Subscriptions.Application.Plans.GetPlan;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/plans")]
public sealed class PlansController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<PlanResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(CreatePlanRequest request, CancellationToken cancellationToken)
    {
        var command = new CreatePlanCommand(
            currentTenant.TenantId,
            request.Name,
            request.Price,
            request.Currency,
            request.Cycle,
            request.TrialDays);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, plan => CreatedAtAction(nameof(GetById), new { planId = plan.Id }, plan));
    }

    [HttpGet("{planId:guid}")]
    [ProducesResponseType<PlanResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid planId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetPlanQuery(currentTenant.TenantId, new PlanId(planId)), cancellationToken);

        return ToActionResult(result, plan => Ok(plan));
    }

    [HttpPost("{planId:guid}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(Guid planId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new DeactivatePlanCommand(currentTenant.TenantId, new PlanId(planId)), cancellationToken);

        return ToActionResult(result);
    }
}