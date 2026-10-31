using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans.Events;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.Plans;

public class PlanTests
{
    [Fact(DisplayName = nameof(Create_WithValidData_ShouldCreateActivePlan))]
    [Trait("Domain", "Plan")]
    public void Create_WithValidData_ShouldCreateActivePlan()
    {
        var tenantId = TenantId.New();
        var price = Money.Of(149.90m);

        var plan = Plan.Create(tenantId, "Plano Ouro", price, BillingCycle.Monthly, 7, TestClock.Now);

        plan.Id.Value.ShouldNotBe(Guid.Empty);
        plan.TenantId.ShouldBe(tenantId);
        plan.Name.ShouldBe("Plano Ouro");
        plan.Price.ShouldBe(price);
        plan.Cycle.ShouldBe(BillingCycle.Monthly);
        plan.TrialDays.ShouldBe(7);
        plan.IsActive.ShouldBeTrue();
        plan.CreatedAt.ShouldBe(TestClock.Now);
    }

    [Fact(DisplayName = nameof(Create_ShouldRaisePlanCreated))]
    [Trait("Domain", "Plan")]
    public void Create_ShouldRaisePlanCreated()
    {
        var plan = Plan.Create(TenantId.New(), "Plano Ouro", Money.Of(149.90m), BillingCycle.Yearly, 0, TestClock.Now);

        var created = plan.DomainEvents.Single().ShouldBeOfType<PlanCreated>();
        created.PlanId.ShouldBe(plan.Id);
        created.TenantId.ShouldBe(plan.TenantId);
        created.Price.ShouldBe(plan.Price);
        created.Cycle.ShouldBe(BillingCycle.Yearly);
        created.OccurredAt.ShouldBe(TestClock.Now);
    }

    [Fact(DisplayName = nameof(Create_ShouldTrimName))]
    [Trait("Domain", "Plan")]
    public void Create_ShouldTrimName()
    {
        var plan = new PlanBuilder().WithName("  Plano Prata  ").Build();

        plan.Name.ShouldBe("Plano Prata");
    }

    [Theory(DisplayName = nameof(Create_WithInvalidName_ShouldThrow))]
    [Trait("Domain", "Plan")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    public void Create_WithInvalidName_ShouldThrow(string? name)
    {
        Should.Throw<DomainException>(() => new PlanBuilder().WithName(name!).Build());
    }

    [Fact(DisplayName = nameof(Create_WithNameTooLong_ShouldThrow))]
    [Trait("Domain", "Plan")]
    public void Create_WithNameTooLong_ShouldThrow()
    {
        var name = new string('a', Plan.NameMaxLength + 1);

        Should.Throw<DomainException>(() => new PlanBuilder().WithName(name).Build());
    }

    [Fact(DisplayName = nameof(Create_WithZeroPrice_ShouldThrow))]
    [Trait("Domain", "Plan")]
    public void Create_WithZeroPrice_ShouldThrow()
    {
        Should.Throw<DomainException>(() => new PlanBuilder().WithPrice(Money.Zero()).Build());
    }

    [Theory(DisplayName = nameof(Create_WithTrialDaysOutOfRange_ShouldThrow))]
    [Trait("Domain", "Plan")]
    [InlineData(-1)]
    [InlineData(Plan.MaxTrialDays + 1)]
    public void Create_WithTrialDaysOutOfRange_ShouldThrow(int trialDays)
    {
        Should.Throw<DomainException>(() => new PlanBuilder().WithTrialDays(trialDays).Build());
    }

    [Fact(DisplayName = nameof(Create_WithUndefinedCycle_ShouldThrow))]
    [Trait("Domain", "Plan")]
    public void Create_WithUndefinedCycle_ShouldThrow()
    {
        Should.Throw<DomainException>(() => new PlanBuilder().WithCycle((BillingCycle)2).Build());
    }

    [Fact(DisplayName = nameof(Create_WithoutTenant_ShouldThrow))]
    [Trait("Domain", "Plan")]
    public void Create_WithoutTenant_ShouldThrow()
    {
        Should.Throw<DomainException>(() => new PlanBuilder().ForTenant(default).Build());
    }

    [Fact(DisplayName = nameof(ChangePrice_ShouldUpdateAndRaiseEvent))]
    [Trait("Domain", "Plan")]
    public void ChangePrice_ShouldUpdateAndRaiseEvent()
    {
        var plan = new PlanBuilder().WithPrice(Money.Of(100m)).Build();

        plan.ChangePrice(Money.Of(120m), TestClock.Now);

        plan.Price.ShouldBe(Money.Of(120m));
        var changed = plan.DomainEvents.Single().ShouldBeOfType<PlanPriceChanged>();
        changed.OldPrice.ShouldBe(Money.Of(100m));
        changed.NewPrice.ShouldBe(Money.Of(120m));
    }

    [Fact(DisplayName = nameof(ChangePrice_ToSamePrice_ShouldNotRaiseEvent))]
    [Trait("Domain", "Plan")]
    public void ChangePrice_ToSamePrice_ShouldNotRaiseEvent()
    {
        var plan = new PlanBuilder().WithPrice(Money.Of(100m)).Build();

        plan.ChangePrice(Money.Of(100.00m), TestClock.Now);

        plan.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(ChangePrice_ToZero_ShouldThrow))]
    [Trait("Domain", "Plan")]
    public void ChangePrice_ToZero_ShouldThrow()
    {
        var plan = new PlanBuilder().Build();

        Should.Throw<DomainException>(() => plan.ChangePrice(Money.Zero(), TestClock.Now));
    }

    [Fact(DisplayName = nameof(Deactivate_ShouldDeactivateAndRaiseEvent))]
    [Trait("Domain", "Plan")]
    public void Deactivate_ShouldDeactivateAndRaiseEvent()
    {
        var plan = new PlanBuilder().Build();

        plan.Deactivate(TestClock.Now);

        plan.IsActive.ShouldBeFalse();
        plan.DomainEvents.Single().ShouldBeOfType<PlanDeactivated>();
    }

    [Fact(DisplayName = nameof(Deactivate_Twice_ShouldBeIdempotent))]
    [Trait("Domain", "Plan")]
    public void Deactivate_Twice_ShouldBeIdempotent()
    {
        var plan = new PlanBuilder().Build();

        plan.Deactivate(TestClock.Now);
        plan.Deactivate(TestClock.Now);

        plan.DomainEvents.Count.ShouldBe(1);
    }
}