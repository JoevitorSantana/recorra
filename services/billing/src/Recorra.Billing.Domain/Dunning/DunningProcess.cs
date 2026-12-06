using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Dunning;

public enum DunningStatus
{
    Running = 1,

    /// <summary>A fatura foi paga durante a régua.</summary>
    Recovered = 2,

    /// <summary>A régua chegou ao fim sem pagamento.</summary>
    Exhausted = 3,

    Canceled = 4,
}

/// <summary>
/// Process manager da régua de cobrança de UMA fatura vencida: guarda em que passo está
/// e quando é a próxima ação. Quem decide o roteiro é a DunningPolicy.
/// </summary>
public sealed class DunningProcess : AggregateRoot<DunningProcessId>
{
    private DunningProcess(
        DunningProcessId id,
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        DateOnly invoiceDueDate,
        DateOnly firstActionOn,
        DateTimeOffset startedAt)
        : base(id)
    {
        TenantId = tenantId;
        InvoiceId = invoiceId;
        SubscriptionId = subscriptionId;
        InvoiceDueDate = invoiceDueDate;
        Status = DunningStatus.Running;
        NextStepIndex = 0;
        NextActionOn = firstActionOn;
        StartedAt = startedAt;
    }

    /// <summary>Usado apenas pelo EF Core.</summary>
    private DunningProcess()
    {
    }

    public TenantId TenantId { get; }

    public InvoiceId InvoiceId { get; }

    public SubscriptionId SubscriptionId { get; }

    public DateOnly InvoiceDueDate { get; }

    public DunningStatus Status { get; private set; }

    public int NextStepIndex { get; private set; }

    /// <summary>Data da próxima ação; nula quando o processo terminou.</summary>
    public DateOnly? NextActionOn { get; private set; }

    public int RetryAttempts { get; private set; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public static DunningProcess Start(
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        DateOnly invoiceDueDate,
        DunningPolicy policy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(invoiceId, "Fatura");
        Guard.NotDefault(subscriptionId, "Assinatura");

        return new DunningProcess(
            DunningProcessId.New(), tenantId, invoiceId, subscriptionId, invoiceDueDate,
            policy.DateOf(0, invoiceDueDate), now);
    }

    public bool IsDue(DateOnly today) => Status == DunningStatus.Running && NextActionOn <= today;

    /// <summary>Executa UM passo. Se vários estiverem atrasados, cada chamada executa o próximo.</summary>
    public DunningAction ExecuteNextStep(DunningPolicy policy, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!IsDue(today))
            throw new DomainException("Não há passo da régua pendente para esta data.");

        if (NextStepIndex >= policy.Steps.Count)
            throw new DomainException("A régua de cobrança mudou e não tem mais o passo esperado.");

        var step = policy.Steps[NextStepIndex];
        NextStepIndex++;

        if (step.Action == DunningAction.RetryCharge)
        {
            RetryAttempts++;

            // Existe um próximo passo: a política garante que a desistência é o último.
            NextActionOn = policy.DateOf(NextStepIndex, InvoiceDueDate);
            Raise(new DunningRetryRequested(Id, InvoiceId, RetryAttempts, now));
        }
        else
        {
            Finish(DunningStatus.Exhausted, now);
            Raise(new DunningExhausted(Id, InvoiceId, now));
        }

        return step.Action;
    }

    /// <summary>A fatura foi paga: a régua para.</summary>
    public void Resolve(DateTimeOffset now)
    {
        if (Status == DunningStatus.Running)
            Finish(DunningStatus.Recovered, now);
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status == DunningStatus.Running)
            Finish(DunningStatus.Canceled, now);
    }

    private void Finish(DunningStatus status, DateTimeOffset now)
    {
        Status = status;
        NextActionOn = null;
        FinishedAt = now;
    }
}