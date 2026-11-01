using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans.DeactivatePlan;
using Recorra.Subscriptions.Application.Plans.GetPlan;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Plans;

public class DeactivateAndGetPlanTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();
    private readonly IPlanQueries _planQueries = Substitute.For<IPlanQueries>();

    [Fact(DisplayName = nameof(Deactivate_ExistingPlan_ShouldDeactivate))]
    [Trait("Application", "DeactivatePlan")]
    public async Task Deactivate_ExistingPlan_ShouldDeactivate()
    {
        var plan = new PlanBuilder().Build();
        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        var handler = new DeactivatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(new DeactivatePlanCommand(plan.TenantId, plan.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        plan.IsActive.ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Deactivate_PlanOfAnotherTenant_ShouldReturnNotFound))]
    [Trait("Application", "DeactivatePlan")]
    public async Task Deactivate_PlanOfAnotherTenant_ShouldReturnNotFound()
    {
        // O repositório só encontra o plano com o tenant correto. Outro tenant → null.
        var plan = new PlanBuilder().Build();
        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        var handler = new DeactivatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(new DeactivatePlanCommand(TenantId.New(), plan.Id), CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.NotFound);
        plan.IsActive.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(Get_ExistingPlan_ShouldReturnResponse))]
    [Trait("Application", "GetPlan")]
    public async Task Get_ExistingPlan_ShouldReturnResponse()
    {
        var plan = new PlanBuilder().Build();
        var response = PlanResponse.FromDomain(plan);
        _planQueries.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(response);
        var handler = new GetPlanQueryHandler(_planQueries);

        var result = await handler.Handle(new GetPlanQuery(plan.TenantId, plan.Id), CancellationToken.None);

        result.Value.ShouldBe(response);
    }

    [Fact(DisplayName = nameof(Get_MissingPlan_ShouldReturnNotFound))]
    [Trait("Application", "GetPlan")]
    public async Task Get_MissingPlan_ShouldReturnNotFound()
    {
        var handler = new GetPlanQueryHandler(_planQueries);

        var result = await handler.Handle(new GetPlanQuery(TenantId.New(), PlanId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("plan_not_found");
    }
}