using System.Globalization;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Invoices;

public sealed class Invoice : AggregateRoot<InvoiceId>
{
    public const int PaymentReferenceMaxLength = 100;
    public const int VoidReasonMaxLength = 500;

    private static readonly Dictionary<InvoiceStatus, InvoiceStatus[]> AllowedTransitions = new()
    {
        [InvoiceStatus.Open] = [InvoiceStatus.Overdue, InvoiceStatus.Paid, InvoiceStatus.Void],
        [InvoiceStatus.Overdue] = [InvoiceStatus.Paid, InvoiceStatus.Void, InvoiceStatus.Uncollectible],
        [InvoiceStatus.Uncollectible] = [InvoiceStatus.Paid],
        [InvoiceStatus.Paid] = [],
        [InvoiceStatus.Void] = [],
    };

    private Invoice(
        InvoiceId id,
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        BillingPeriod period,
        Money total,
        DateTimeOffset issuedAt)
        : base(id)
    {
        TenantId = tenantId;
        SubscriptionId = subscriptionId;
        CustomerId = customerId;
        PeriodIndex = period.Index;
        PeriodStart = period.Start;
        PeriodEnd = period.End;
        DueDate = period.Start;
        Total = total;
        Status = InvoiceStatus.Open;
        IssuedAt = issuedAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private Invoice()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public SubscriptionId SubscriptionId { get; }

    public CustomerId CustomerId { get; }

    /// <summary>Junto com SubscriptionId, forma a chave natural: uma fatura por período.</summary>
    public int PeriodIndex { get; }

    public DateOnly PeriodStart { get; }

    public DateOnly PeriodEnd { get; }

    /// <summary>Cobrança antecipada: vence no primeiro dia do período.</summary>
    public DateOnly DueDate { get; }

    public Money Total { get; }

    public InvoiceStatus Status { get; private set; }

    public DateTimeOffset IssuedAt { get; }

    public DateTimeOffset? PaidAt { get; private set; }

    public string? PaymentReference { get; private set; }

    public string? VoidReason { get; private set; }

    public static Invoice Issue(
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        BillingPeriod period,
        Money total,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(total);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(customerId, "Cliente");

        var invoice = new Invoice(InvoiceId.New(), tenantId, subscriptionId, customerId, period, total, now);
        invoice.Raise(new InvoiceIssued(invoice.Id, invoice.PeriodIndex, now));
        return invoice;
    }

    public void MarkPaid(string paymentReference, DateTimeOffset paidAt)
    {
        var reference = Guard.Length(
            Guard.NotNullOrWhiteSpace(paymentReference, "Referência do pagamento"),
            1,
            PaymentReferenceMaxLength,
            "Referência do pagamento");

        if (Status == InvoiceStatus.Paid)
        {
            // Mesma referência: é o mesmo pagamento chegando de novo. Outra: pagaram duas vezes.
            if (reference != PaymentReference)
                Raise(new DuplicatePaymentReceived(Id, reference, paidAt));
            return;
        }

        if (Status == InvoiceStatus.Void)
        {
            Raise(new PaymentReceivedForVoidedInvoice(Id, reference, paidAt));
            return;
        }

        TransitionTo(InvoiceStatus.Paid);
        PaidAt = paidAt;
        PaymentReference = reference;
        Raise(new InvoicePaid(Id, PeriodIndex, reference, paidAt));
    }

    public void MarkOverdue(DateOnly today, DateTimeOffset now)
    {
        // Paga, anulada ou já vencida: não há o que vencer (inclusive a corrida com o pagamento).
        if (Status != InvoiceStatus.Open)
            return;

        if (today <= DueDate)
            throw new DomainException(
                $"A fatura vence em {DueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} e ainda pode ser paga.");

        TransitionTo(InvoiceStatus.Overdue);
        Raise(new InvoiceOverdue(Id, PeriodIndex, now));
    }

    public void Void(string reason, DateTimeOffset now)
    {
        if (Status == InvoiceStatus.Void)
            return;

        // Valida ANTES de alterar o estado.
        var validReason = Guard.Length(
            Guard.NotNullOrWhiteSpace(reason, "Motivo da anulação"), 1, VoidReasonMaxLength, "Motivo da anulação");

        TransitionTo(InvoiceStatus.Void);
        VoidReason = validReason;
        Raise(new InvoiceVoided(Id, PeriodIndex, validReason, now));
    }

    public void MarkUncollectible(DateTimeOffset now)
    {
        if (Status == InvoiceStatus.Uncollectible)
            return;

        TransitionTo(InvoiceStatus.Uncollectible);
        Raise(new InvoiceMarkedUncollectible(Id, PeriodIndex, now));
    }

    private void TransitionTo(InvoiceStatus next)
    {
        if (!AllowedTransitions[Status].Contains(next))
            throw new InvalidInvoiceTransitionException(Status, next);

        Status = next;
    }
}