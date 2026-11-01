using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation.TestHelper;
using NSubstitute;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans.CreatePlan;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.UnitTests.UseCases.Plans;

public class CreatePlanTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();

    [Fact(DisplayName = nameof(Handle_ValidCommand_ShouldAddPlanAndReturnResponse))]
    [Trait("Application", "CreatePlan")]
    public async Task Handle_ValidCommand_ShouldAddPlanAndReturnResponse()
    {
        var handler = new CreatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());
        var command = ValidCommand();

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.ShouldBe(command.Name);
        result.Value.Price.ShouldBe(command.Price);
        result.Value.IsActive.ShouldBeTrue();
        result.Value.CreatedAt.ShouldBe(ApplicationTestClock.UtcNow);
        await _planRepository.Received(1).AddAsync(
            Arg.Is<Plan>(plan => plan.Id.Value == result.Value.Id && plan.TenantId == command.TenantId),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Validator_ValidCommand_ShouldPass))]
    [Trait("Application", "CreatePlan")]
    public void Validator_ValidCommand_ShouldPass()
    {
        new CreatePlanCommandValidator().TestValidate(ValidCommand()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact(DisplayName = nameof(Validator_InvalidCommand_ShouldReportEveryField))]
    [Trait("Application", "CreatePlan")]
    public void Validator_InvalidCommand_ShouldReportEveryField()
    {
        var command = new CreatePlanCommand(default, "", -1m, "real", (BillingCycle)2, 999);

        var result = new CreatePlanCommandValidator().TestValidate(command);

        // Notification Pattern: todos os erros de uma vez.
        result.ShouldHaveValidationErrorFor(c => c.TenantId);
        result.ShouldHaveValidationErrorFor(c => c.Name);
        result.ShouldHaveValidationErrorFor(c => c.Price);
        result.ShouldHaveValidationErrorFor(c => c.Currency);
        result.ShouldHaveValidationErrorFor(c => c.Cycle);
        result.ShouldHaveValidationErrorFor(c => c.TrialDays);
    }

    [Fact(DisplayName = nameof(Validator_PriceWithThreeDecimals_ShouldFail))]
    [Trait("Application", "CreatePlan")]
    public void Validator_PriceWithThreeDecimals_ShouldFail()
    {
        var command = ValidCommand() with { Price = 10.999m };

        new CreatePlanCommandValidator().TestValidate(command).ShouldHaveValidationErrorFor(c => c.Price);
    }

    private static CreatePlanCommand ValidCommand() =>
        new(TenantId.New(), "Plano Ouro", 149.90m, "BRL", BillingCycle.Monthly, 7);
}