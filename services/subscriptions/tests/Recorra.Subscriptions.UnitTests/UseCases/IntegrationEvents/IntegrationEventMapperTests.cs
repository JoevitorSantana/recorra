using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Subscriptions;
using Recorra.Subscriptions.Application.IntegrationEvents;
using Recorra.Subscriptions.Domain.Plans.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.IntegrationEvents;

public class IntegrationEventMapperTests
{
    private readonly SubscriptionsIntegrationEventMapper _mapper = new();

    [Fact(DisplayName = nameof(SubscriptionCreated_ShouldMapToV1WithPrimitivesAndSameEventId))]
    [Trait("Application", "IntegrationEvents")]
    public void SubscriptionCreated_ShouldMapToV1WithPrimitivesAndSameEventId()
    {
        var plan = new PlanBuilder().WithPrice(Money.Of(149.90m)).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 11, 10), TestClock.Now);
        var domainEvent = subscription.DomainEvents.Single();

        var outgoing = _mapper.Map(subscription, domainEvent).Single();

        outgoing.Topic.ShouldBe(SubscriptionTopics.Subscription);
        outgoing.Key.ShouldBe(subscription.Id.ToString());
        var contract = outgoing.Event.ShouldBeOfType<SubscriptionCreatedV1>();
        contract.EventId.ShouldBe(domainEvent.EventId);
        contract.TenantId.ShouldBe(plan.TenantId.Value);
        contract.PriceAmount.ShouldBe(149.90m);
        contract.Cycle.ShouldBe("Monthly");
        contract.Status.ShouldBe("Active");
        contract.BillingAnchor.ShouldBe(new DateOnly(2026, 11, 10));
    }

    [Fact(DisplayName = nameof(SubscriptionCanceled_ShouldTakeTenantFromAggregate))]
    [Trait("Application", "IntegrationEvents")]
    public void SubscriptionCanceled_ShouldTakeTenantFromAggregate()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.Cancel("Cliente pediu", TestClock.Now);

        var contract = _mapper.Map(subscription, subscription.DomainEvents.Single()).Single().Event
            .ShouldBeOfType<SubscriptionCanceledV1>();

        contract.TenantId.ShouldBe(subscription.TenantId.Value);
        contract.Reason.ShouldBe("Cliente pediu");
    }

    [Fact(DisplayName = nameof(InternalEvents_ShouldNotLeaveTheService))]
    [Trait("Application", "IntegrationEvents")]
    public void InternalEvents_ShouldNotLeaveTheService()
    {
        var plan = Domain.Plans.Plan.Create(TenantId.New(), "Plano", Money.Of(10m), Domain.Plans.BillingCycle.Monthly, 0, TestClock.Now);

        var outgoing = _mapper.Map(plan, plan.DomainEvents.OfType<PlanCreated>().Single());

        outgoing.ShouldBeEmpty();
    }
}