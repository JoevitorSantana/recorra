using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.Subscriptions;

public class SubscriptionCreationTests
{
    [Fact(DisplayName = nameof(Create_WithoutTrial_ShouldBeActiveAndAnchoredOnStartDate))]
    [Trait("Domain", "Subscription")]
    public void Create_WithoutTrial_ShouldBeActiveAndAnchoredOnStartDate()
    {
        var plan = new PlanBuilder().WithTrialDays(0).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        var startDate = new DateOnly(2026, 11, 10);

        var subscription = Subscription.Create(customer, plan, startDate, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.TenantId.ShouldBe(plan.TenantId);
        subscription.CustomerId.ShouldBe(customer.Id);
        subscription.PlanId.ShouldBe(plan.Id);
        subscription.StartDate.ShouldBe(startDate);
        subscription.TrialEndsOn.ShouldBeNull();
        subscription.BillingAnchor.ShouldBe(startDate);
        subscription.LastPaidPeriodIndex.ShouldBe(Subscription.NoPeriodPaid);
    }

    [Fact(DisplayName = nameof(Create_WithTrial_ShouldBeTrialingAndAnchoredOnTrialEnd))]
    [Trait("Domain", "Subscription")]
    public void Create_WithTrial_ShouldBeTrialingAndAnchoredOnTrialEnd()
    {
        var plan = new PlanBuilder().WithTrialDays(14).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        var startDate = new DateOnly(2026, 11, 10);

        var subscription = Subscription.Create(customer, plan, startDate, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);
        subscription.TrialEndsOn.ShouldBe(new DateOnly(2026, 11, 24));
        subscription.BillingAnchor.ShouldBe(new DateOnly(2026, 11, 24));
    }

    [Fact(DisplayName = nameof(Create_ShouldRaiseSubscriptionCreated))]
    [Trait("Domain", "Subscription")]
    public void Create_ShouldRaiseSubscriptionCreated()
    {
        var plan = new PlanBuilder().Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();

        var subscription = Subscription.Create(customer, plan, TestClock.Today, TestClock.Now);

        var created = subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionCreated>();
        created.SubscriptionId.ShouldBe(subscription.Id);
        created.TenantId.ShouldBe(plan.TenantId);
        created.Price.ShouldBe(plan.Price);
        created.Status.ShouldBe(SubscriptionStatus.Active);
        created.BillingAnchor.ShouldBe(subscription.BillingAnchor);
    }

    [Fact(DisplayName = nameof(Create_ShouldFreezePlanPrice))]
    [Trait("Domain", "Subscription")]
    public void Create_ShouldFreezePlanPrice()
    {
        var plan = new PlanBuilder().WithPrice(Money.Of(100m)).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        var subscription = Subscription.Create(customer, plan, TestClock.Today, TestClock.Now);

        plan.ChangePrice(Money.Of(150m), TestClock.Now);

        subscription.Price.ShouldBe(Money.Of(100m));
    }

    [Fact(DisplayName = nameof(Create_WithInactivePlan_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    public void Create_WithInactivePlan_ShouldThrow()
    {
        var plan = new PlanBuilder().Inactive().Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();

        Should.Throw<DomainException>(() => Subscription.Create(customer, plan, TestClock.Today, TestClock.Now));
    }

    [Fact(DisplayName = nameof(Create_WithCustomerFromAnotherTenant_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    public void Create_WithCustomerFromAnotherTenant_ShouldThrow()
    {
        var plan = new PlanBuilder().ForTenant(TenantId.New()).Build();
        var customer = new CustomerBuilder().ForTenant(TenantId.New()).Build();

        Should.Throw<DomainException>(() => Subscription.Create(customer, plan, TestClock.Today, TestClock.Now));
    }

    [Fact(DisplayName = nameof(PeriodAt_ShouldUseBillingAnchorAndCycle))]
    [Trait("Domain", "Subscription")]
    public void PeriodAt_ShouldUseBillingAnchorAndCycle()
    {
        var subscription = new SubscriptionBuilder().StartingOn(new DateOnly(2026, 1, 31)).Build();

        var secondPeriod = subscription.PeriodAt(1);

        secondPeriod.Start.ShouldBe(new DateOnly(2026, 2, 28));
        secondPeriod.End.ShouldBe(new DateOnly(2026, 3, 30));
    }
}