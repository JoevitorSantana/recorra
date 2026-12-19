using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions.Events;

namespace Recorra.Subscriptions.Domain.Subscriptions;

public sealed class Subscription : AggregateRoot<SubscriptionId>
{
    /// <summary>Valor de <see cref="LastPaidPeriodIndex"/> quando nenhum período foi pago.</summary>
    public const int NoPeriodPaid = -1;

    public const int CancellationReasonMaxLength = 500;

    /// <summary>Tabela de transições permitidas: a máquina de estados inteira em um só lugar.</summary>
    private static readonly Dictionary<SubscriptionStatus, SubscriptionStatus[]> AllowedTransitions = new()
    {
        [SubscriptionStatus.Trialing] = [SubscriptionStatus.Active, SubscriptionStatus.PastDue, SubscriptionStatus.Canceled],
        [SubscriptionStatus.Active] = [SubscriptionStatus.PastDue, SubscriptionStatus.Canceled],
        [SubscriptionStatus.PastDue] = [SubscriptionStatus.Active, SubscriptionStatus.Suspended, SubscriptionStatus.Canceled],
        [SubscriptionStatus.Suspended] = [SubscriptionStatus.Active, SubscriptionStatus.Canceled],
        [SubscriptionStatus.Canceled] = [],
    };

    private Subscription(
        SubscriptionId id,
        TenantId tenantId,
        CustomerId customerId,
        PlanId planId,
        Money price,
        BillingCycle cycle,
        SubscriptionStatus status,
        DateOnly startDate,
        DateOnly? trialEndsOn,
        DateOnly billingAnchor,
        DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        CustomerId = customerId;
        PlanId = planId;
        Price = price;
        Cycle = cycle;
        Status = status;
        StartDate = startDate;
        TrialEndsOn = trialEndsOn;
        BillingAnchor = billingAnchor;
        LastPaidPeriodIndex = NoPeriodPaid;
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core, que preenche as propriedades a partir do banco.
    private Subscription()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    /// <summary>Referência por Id: agregados nunca guardam outros agregados.</summary>
    public CustomerId CustomerId { get; }

    public PlanId PlanId { get; }

    /// <summary>Preço congelado no momento da contratação.</summary>
    public Money Price { get; }

    public BillingCycle Cycle { get; }

    public SubscriptionStatus Status { get; private set; }

    public DateOnly StartDate { get; }

    public DateOnly? TrialEndsOn { get; }

    /// <summary>Data de referência para calcular todos os períodos (ver BillingPeriod).</summary>
    public DateOnly BillingAnchor { get; }

    /// <summary>Maior índice de período pago; base da idempotência de pagamentos.</summary>
    public int LastPaidPeriodIndex { get; private set; }

    public string? CancellationReason { get; private set; }

    public DateTimeOffset? CanceledAt { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public static Subscription Create(Customer customer, Plan plan, DateOnly startDate, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(plan);

        if (customer.TenantId != plan.TenantId)
            throw new DomainException("Cliente e plano pertencem a tenants diferentes.");

        if (!plan.IsActive)
            throw new DomainException("Não é possível assinar um plano inativo.");

        var hasTrial = plan.TrialDays > 0;
        DateOnly? trialEndsOn = hasTrial ? startDate.AddDays(plan.TrialDays) : null;
        var status = hasTrial ? SubscriptionStatus.Trialing : SubscriptionStatus.Active;
        var billingAnchor = trialEndsOn ?? startDate;

        var subscription = new Subscription(
            SubscriptionId.New(),
            plan.TenantId,
            customer.Id,
            plan.Id,
            plan.Price,
            plan.Cycle,
            status,
            startDate,
            trialEndsOn,
            billingAnchor,
            now);

        subscription.Raise(new SubscriptionCreated(
            subscription.Id,
            subscription.TenantId,
            subscription.CustomerId,
            subscription.PlanId,
            subscription.Price,
            subscription.Cycle,
            subscription.Status,
            subscription.BillingAnchor,
            subscription.TrialEndsOn,
            now));

        return subscription;
    }

    public BillingPeriod PeriodAt(int index) => BillingPeriod.For(BillingAnchor, Cycle, index);

    public void EndTrial(DateTimeOffset now)
    {
        // A tabela permitiria PastDue → Active, mas "encerrar trial" só faz sentido em Trialing.
        if (Status != SubscriptionStatus.Trialing)
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Active);

        TransitionTo(SubscriptionStatus.Active);
        Raise(new SubscriptionActivated(Id, now));
    }

    public void RegisterPayment(int periodIndex, DateTimeOffset now)
    {
        EnsureValidPeriodIndex(periodIndex);

        // Idempotência de domínio: período já pago (ou anterior) → nada a fazer.
        if (periodIndex <= LastPaidPeriodIndex)
            return;

        LastPaidPeriodIndex = periodIndex;

        // Corrida pagamento × cancelamento: continua cancelada, mas o fato é registrado.
        if (Status == SubscriptionStatus.Canceled)
        {
            Raise(new PaymentReceivedAfterCancellation(Id, periodIndex, now));
            return;
        }

        var previousStatus = Status;
        if (previousStatus != SubscriptionStatus.Active)
            TransitionTo(SubscriptionStatus.Active);

        Raise(new SubscriptionPaymentRegistered(Id, periodIndex, now));

        if (previousStatus == SubscriptionStatus.Trialing)
            Raise(new SubscriptionActivated(Id, now));
        else if (previousStatus is SubscriptionStatus.PastDue or SubscriptionStatus.Suspended)
            Raise(new SubscriptionReactivated(Id, previousStatus, now));
    }

    public void MarkPastDue(int periodIndex, DateTimeOffset now)
    {
        EnsureValidPeriodIndex(periodIndex);

        // Corrida pagamento × vencimento: a fatura deste período já foi paga.
        if (periodIndex <= LastPaidPeriodIndex)
            return;

        // Já inadimplente ou encerrada: o novo vencimento não muda nada.
        if (Status is SubscriptionStatus.PastDue or SubscriptionStatus.Suspended or SubscriptionStatus.Canceled)
            return;

        TransitionTo(SubscriptionStatus.PastDue);
        Raise(new SubscriptionPastDue(Id, periodIndex, now));
    }

    public void Suspend(DateTimeOffset now)
    {
        if (Status == SubscriptionStatus.Suspended)
            return;

        TransitionTo(SubscriptionStatus.Suspended);
        Raise(new SubscriptionSuspended(Id, now));
    }

    /// <summary>
    /// A régua de cobrança desistiu da fatura do período. Tolera eventos fora de ordem:
    /// ignora períodos já pagos e passa por PastDue se o vencimento ainda não tinha chegado.
    /// </summary>
    public void SuspendForNonPayment(int periodIndex, DateTimeOffset now)
    {
        EnsureValidPeriodIndex(periodIndex);

        if (periodIndex <= LastPaidPeriodIndex)
            return;

        if (Status is SubscriptionStatus.Suspended or SubscriptionStatus.Canceled)
            return;

        MarkPastDue(periodIndex, now);
        Suspend(now);
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status == SubscriptionStatus.Canceled)
            return;

        // Valida ANTES de alterar qualquer estado.
        var validReason = Guard.Length(
            Guard.NotNullOrWhiteSpace(reason, "Motivo do cancelamento"),
            1,
            CancellationReasonMaxLength,
            "Motivo do cancelamento");

        TransitionTo(SubscriptionStatus.Canceled);
        CancellationReason = validReason;
        CanceledAt = now;
        Raise(new SubscriptionCanceled(Id, validReason, now));
    }

    private void TransitionTo(SubscriptionStatus next)
    {
        if (!AllowedTransitions[Status].Contains(next))
            throw new InvalidSubscriptionTransitionException(Status, next);

        Status = next;
    }

    private static void EnsureValidPeriodIndex(int periodIndex)
    {
        if (periodIndex < 0)
            throw new DomainException("O índice do período não pode ser negativo.");
    }
}