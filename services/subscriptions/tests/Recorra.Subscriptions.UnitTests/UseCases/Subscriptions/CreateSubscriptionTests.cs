using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation.TestHelper;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Subscriptions;

public class CreateSubscriptionTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();
    private readonly ICustomerRepository _customerRepository = Substitute.For<ICustomerRepository>();
    private readonly ISubscriptionRepository _subscriptionRepository = Substitute.For<ISubscriptionRepository>();

    [Fact(DisplayName = nameof(Handle_WithoutStartDate_ShouldStartOnBusinessToday))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_WithoutStartDate_ShouldStartOnBusinessToday()
    {
        var (plan, customer) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id), CancellationToken.None);

        // 01/11 02:00 UTC é 31/10 23:00 em São Paulo: a data de negócio é 31/10.
        result.Value.StartDate.ShouldBe(new DateOnly(2026, 10, 31));
        result.Value.Status.ShouldBe(SubscriptionStatus.Active);
        await _subscriptionRepository.Received(1).AddAsync(Arg.Any<Subscription>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Handle_WithStartDate_ShouldUseIt))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_WithStartDate_ShouldUseIt()
    {
        var (plan, customer) = ArrangeExisting();
        var startDate = new DateOnly(2026, 11, 15);

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id, startDate), CancellationToken.None);

        result.Value.StartDate.ShouldBe(startDate);
        result.Value.BillingAnchor.ShouldBe(startDate);
    }

    [Fact(DisplayName = nameof(Handle_PlanNotFound_ShouldReturnNotFound))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_PlanNotFound_ShouldReturnNotFound()
    {
        var (plan, customer) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, PlanId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("plan_not_found");
        await _subscriptionRepository.DidNotReceive().AddAsync(Arg.Any<Subscription>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Handle_CustomerNotFound_ShouldReturnNotFound))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_CustomerNotFound_ShouldReturnNotFound()
    {
        var (plan, _) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, CustomerId.New(), plan.Id), CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.NotFound);
        result.Error.Code.ShouldBe("customer_not_found");
    }

    [Fact(DisplayName = nameof(Handle_InactivePlan_ShouldLetDomainExceptionPropagate))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_InactivePlan_ShouldLetDomainExceptionPropagate()
    {
        // O handler não captura: quem converte é o DomainExceptionBehavior (testado na seção 2.11).
        var (plan, customer) = ArrangeExisting(new PlanBuilder().Inactive());

        await Should.ThrowAsync<DomainException>(() => CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id), CancellationToken.None));
    }

    [Theory(DisplayName = nameof(Validator_StartDateOutsideWindow_ShouldFail))]
    [Trait("Application", "CreateSubscription")]
    [InlineData(-1)]
    [InlineData(CreateSubscriptionCommandValidator.MaxDaysInFuture + 1)]
    public void Validator_StartDateOutsideWindow_ShouldFail(int daysFromBusinessToday)
    {
        var businessToday = new DateOnly(2026, 10, 31);
        var command = new CreateSubscriptionCommand(
            TenantId.New(), CustomerId.New(), PlanId.New(),
            businessToday.AddDays(daysFromBusinessToday));

        var result = new CreateSubscriptionCommandValidator(ApplicationTestClock.Create()).TestValidate(command);

        result.ShouldHaveValidationErrorFor(c => c.StartDate);
    }

    [Fact(DisplayName = nameof(Validator_StartDateToday_ShouldPass))]
    [Trait("Application", "CreateSubscription")]
    public void Validator_StartDateToday_ShouldPass()
    {
        var command = new CreateSubscriptionCommand(
            TenantId.New(), CustomerId.New(), PlanId.New(),
            new DateOnly(2026, 10, 31));

        var result = new CreateSubscriptionCommandValidator(ApplicationTestClock.Create()).TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(c => c.StartDate);
    }

    private CreateSubscriptionCommandHandler CreateHandler() => new(
        _planRepository, _customerRepository, _subscriptionRepository, ApplicationTestClock.Create());

    private (Plan Plan, Customer Customer) ArrangeExisting(PlanBuilder? planBuilder = null)
    {
        var plan = (planBuilder ?? new PlanBuilder()).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();

        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        _customerRepository.GetByIdAsync(plan.TenantId, customer.Id, Arg.Any<CancellationToken>()).Returns(customer);

        return (plan, customer);
    }
}