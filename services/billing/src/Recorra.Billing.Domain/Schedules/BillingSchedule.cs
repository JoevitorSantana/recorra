using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Schedules;

/// <summary>
/// Réplica local da assinatura com o que o Billing precisa para faturar, e o "ponteiro"
/// do próximo período. A identidade é o próprio SubscriptionId: uma agenda por assinatura.
/// </summary>
public sealed class BillingSchedule : AggregateRoot<SubscriptionId>
{
    /// <summary>Faixa de antecedência do Pix Automático (FAQ do BCB): de 2 a 10 dias antes.</summary>
    public const int MinLeadDays = 2;
    public const int MaxLeadDays = 10;

    private BillingSchedule(
        SubscriptionId subscriptionId,
        TenantId tenantId,
        CustomerId customerId,
        Money price,
        BillingCycle cycle,
        DateOnly billingAnchor,
        int leadDays,
        DateTimeOffset createdAt)
        : base(subscriptionId)
    {
        TenantId = tenantId;
        CustomerId = customerId;
        Price = price;
        Cycle = cycle;
        BillingAnchor = billingAnchor;
        LeadDays = leadDays;
        Status = BillingScheduleStatus.Active;
        NextPeriodIndex = 0;
        NextInvoiceOn = InvoiceDateFor(0);
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private BillingSchedule()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public CustomerId CustomerId { get; }

    /// <summary>Preço congelado da assinatura (o mesmo que o Subscriptions congelou).</summary>
    public Money Price { get; }

    public BillingCycle Cycle { get; }

    public DateOnly BillingAnchor { get; }

    public int LeadDays { get; }

    public BillingScheduleStatus Status { get; private set; }

    /// <summary>Próximo período a faturar. É o checkpoint do job: avança na mesma transação da fatura.</summary>
    public int NextPeriodIndex { get; private set; }

    /// <summary>Data a partir da qual a fatura do próximo período pode ser emitida.</summary>
    public DateOnly NextInvoiceOn { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public static BillingSchedule Create(
        SubscriptionId subscriptionId,
        TenantId tenantId,
        CustomerId customerId,
        Money price,
        BillingCycle cycle,
        DateOnly billingAnchor,
        int leadDays,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(price);
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(customerId, "Cliente");
        Guard.EnumDefined(cycle, "Ciclo de cobrança");
        Guard.InRange(leadDays, MinLeadDays, MaxLeadDays, "Antecedência da fatura (dias)");

        return new BillingSchedule(subscriptionId, tenantId, customerId, price, cycle, billingAnchor, leadDays, now);
    }

    public BillingPeriod PeriodAt(int index) => BillingPeriod.For(BillingAnchor, Cycle, index);

    public BillingPeriod NextPeriod() => PeriodAt(NextPeriodIndex);

    public bool IsDue(DateOnly today) => Status == BillingScheduleStatus.Active && NextInvoiceOn <= today;

    /// <summary>A fatura do período atual existe: aponta para o próximo.</summary>
    public void Advance()
    {
        if (Status != BillingScheduleStatus.Active)
            throw new DomainException("Só uma agenda ativa avança para o próximo período.");

        NextPeriodIndex++;
        NextInvoiceOn = InvoiceDateFor(NextPeriodIndex);
    }

    public void Pause()
    {
        if (Status == BillingScheduleStatus.Active)
            Status = BillingScheduleStatus.Paused;
    }

    public void Resume(DateOnly today)
    {
        // Ativa: nada a fazer. Encerrada: é final, mesmo que o evento chegue fora de ordem.
        if (Status != BillingScheduleStatus.Paused)
            return;

        Status = BillingScheduleStatus.Active;

        // Sem cobrança retroativa dos períodos que terminaram durante a pausa.
        while (PeriodAt(NextPeriodIndex).End < today)
            NextPeriodIndex++;

        NextInvoiceOn = InvoiceDateFor(NextPeriodIndex);
    }

    public void End() => Status = BillingScheduleStatus.Ended;

    private DateOnly InvoiceDateFor(int periodIndex) => PeriodAt(periodIndex).Start.AddDays(-LeadDays);
}