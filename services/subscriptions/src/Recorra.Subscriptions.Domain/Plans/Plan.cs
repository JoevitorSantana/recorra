using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;
using Recorra.Subscriptions.Domain.Plans.Events;

namespace Recorra.Subscriptions.Domain.Plans;

public sealed class Plan : AggregateRoot<PlanId>
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 120;
    public const int MaxTrialDays = 90;

    private Plan(
        PlanId id,
        TenantId tenantId,
        string name,
        Money price,
        BillingCycle cycle,
        int trialDays,
        DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        Name = name;
        Price = price;
        Cycle = cycle;
        TrialDays = trialDays;
        IsActive = true;
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core, que preenche as propriedades a partir do banco.
    private Plan()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public string Name { get; private set; }

    public Money Price { get; private set; }

    public BillingCycle Cycle { get; }

    public int TrialDays { get; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public static Plan Create(
        TenantId tenantId,
        string name,
        Money price,
        BillingCycle cycle,
        int trialDays,
        DateTimeOffset now)
    {
        Guard.NotDefault(tenantId, "Tenant");
        var validName = ValidateName(name);
        ValidatePrice(price);
        Guard.EnumDefined(cycle, "Ciclo de cobrança");
        Guard.InRange(trialDays, 0, MaxTrialDays, "Dias de trial");

        var plan = new Plan(PlanId.New(), tenantId, validName, price, cycle, trialDays, now);
        plan.Raise(new PlanCreated(plan.Id, tenantId, validName, price, cycle, trialDays, now));

        return plan;
    }

    public void ChangePrice(Money newPrice, DateTimeOffset now)
    {
        ValidatePrice(newPrice);

        if (newPrice == Price)
            return;

        var oldPrice = Price;
        Price = newPrice;
        Raise(new PlanPriceChanged(Id, oldPrice, newPrice, now));
    }

    public void Deactivate(DateTimeOffset now)
    {
        if (!IsActive)
            return;

        IsActive = false;
        Raise(new PlanDeactivated(Id, now));
    }

    private static string ValidateName(string? name)
    {
        var trimmed = Guard.NotNullOrWhiteSpace(name, "Nome do plano");
        return Guard.Length(trimmed, NameMinLength, NameMaxLength, "Nome do plano");
    }

    private static void ValidatePrice(Money price)
    {
        ArgumentNullException.ThrowIfNull(price);

        if (price.IsZero)
            throw new DomainException("O preço do plano deve ser maior que zero.");
    }
}
