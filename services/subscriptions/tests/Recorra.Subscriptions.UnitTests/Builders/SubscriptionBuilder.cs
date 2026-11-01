using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.UnitTests.Builders;

internal sealed class SubscriptionBuilder
{
    private Plan? _plan;
    private Customer? _customer;
    private DateOnly _startDate = TestClock.Today;
    private SubscriptionStatus _status = SubscriptionStatus.Active;

    public SubscriptionBuilder WithPlan(Plan plan)
    {
        _plan = plan;
        return this;
    }

    public SubscriptionBuilder WithCustomer(Customer customer)
    {
        _customer = customer;
        return this;
    }

    public SubscriptionBuilder StartingOn(DateOnly startDate)
    {
        _startDate = startDate;
        return this;
    }

    public SubscriptionBuilder InStatus(SubscriptionStatus status)
    {
        _status = status;
        return this;
    }

    public Subscription Build()
    {
        var plan = _plan ?? new PlanBuilder()
            .WithTrialDays(_status == SubscriptionStatus.Trialing ? 7 : 0)
            .Build();
        var customer = _customer ?? new CustomerBuilder().ForTenant(plan.TenantId).Build();

        var subscription = Subscription.Create(customer, plan, _startDate, TestClock.Now);
        DriveTo(subscription, _status);

        subscription.ClearDomainEvents();
        return subscription;
    }

    /// <summary>Leva a assinatura ao estado desejado usando apenas métodos de negócio.</summary>
    private static void DriveTo(Subscription subscription, SubscriptionStatus target)
    {
        if (subscription.Status == target)
            return;

        if (subscription.Status == SubscriptionStatus.Trialing && target != SubscriptionStatus.Canceled)
            subscription.EndTrial(TestClock.Now);

        switch (target)
        {
            case SubscriptionStatus.Active:
                break;
            case SubscriptionStatus.PastDue:
                subscription.MarkPastDue(0, TestClock.Now);
                break;
            case SubscriptionStatus.Suspended:
                subscription.MarkPastDue(0, TestClock.Now);
                subscription.Suspend(TestClock.Now);
                break;
            case SubscriptionStatus.Canceled:
                subscription.Cancel("Cancelado pelo builder de testes", TestClock.Now);
                break;
            case SubscriptionStatus.Trialing:
                throw new InvalidOperationException("Para obter Trialing, use um plano com dias de trial.");
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target, null);
        }
    }
}