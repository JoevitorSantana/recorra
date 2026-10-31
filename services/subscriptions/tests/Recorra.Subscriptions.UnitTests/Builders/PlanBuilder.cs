using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Bogus;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.UnitTests.Builders;

internal sealed class PlanBuilder
{
    private readonly Faker _faker = new("pt_BR");
    private TenantId _tenantId = TenantId.New();
    private string _name;
    private Money _price = Money.Of(99.90m);
    private BillingCycle _cycle = BillingCycle.Monthly;
    private int _trialDays;
    private bool _inactive;

    public PlanBuilder() => _name = $"Plano {_faker.Commerce.ProductName()}";

    public PlanBuilder ForTenant(TenantId tenantId)
    {
        _tenantId = tenantId;
        return this;
    }

    public PlanBuilder WithName(string name)
    {
        _name = name;
        return this;
    }

    public PlanBuilder WithPrice(Money price)
    {
        _price = price;
        return this;
    }

    public PlanBuilder WithCycle(BillingCycle cycle)
    {
        _cycle = cycle;
        return this;
    }

    public PlanBuilder WithTrialDays(int trialDays)
    {
        _trialDays = trialDays;
        return this;
    }

    public PlanBuilder Inactive()
    {
        _inactive = true;
        return this;
    }

    public Plan Build()
    {
        var plan = Plan.Create(_tenantId, _name, _price, _cycle, _trialDays, TestClock.Now);

        if (_inactive)
            plan.Deactivate(TestClock.Now);

        // O builder entrega o agregado "limpo": os eventos da criação não
        // devem poluir as asserções de quem vai testar outra coisa.
        plan.ClearDomainEvents();
        return plan;
    }
}