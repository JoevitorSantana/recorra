using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;
using Recorra.Payments.Domain.Common;
using Recorra.Payments.Domain.Mandates.Events;

namespace Recorra.Payments.Domain.Mandates;

/// <summary>A autorização do pagador para débitos recorrentes (a "recorrência" do Pix Automático).</summary>
public sealed class Mandate : AggregateRoot<MandateId>
{
    public const int PayerNameMaxLength = 140;
    public const int MaxPspAttempts = 10;

    private Mandate(
        MandateId id,
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        string payerName,
        string payerDocument,
        Money maxAmount,
        DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        SubscriptionId = subscriptionId;
        CustomerId = customerId;
        PayerName = payerName;
        PayerDocument = payerDocument;
        MaxAmount = maxAmount;
        PspRecurrenceId = "RN" + id.Value.ToString("N");
        Status = MandateStatus.Pending;
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private Mandate()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public SubscriptionId SubscriptionId { get; }

    public CustomerId CustomerId { get; }

    public string PayerName { get; }

    /// <summary>CPF ou CNPJ, só dígitos. Dado pessoal: fica neste serviço e no PSP, nunca nos eventos.</summary>
    public string PayerDocument { get; }

    /// <summary>Valor máximo que o pagador autorizou por débito.</summary>
    public Money MaxAmount { get; }

    /// <summary>Id da recorrência no PSP, escolhido por nós (idempotência, como o txid).</summary>
    public string PspRecurrenceId { get; }

    public MandateStatus Status { get; private set; }

    public string? EndReason { get; private set; }

    public int PspAttempts { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset? NextPspAttemptAt { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset? SubmittedAt { get; private set; }

    public DateTimeOffset? ActivatedAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public static Mandate Create(
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        string payerName,
        string payerDocument,
        Money maxAmount,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(maxAmount);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(customerId, "Cliente");

        var name = Guard.Length(Guard.NotNullOrWhiteSpace(payerName, "Nome do pagador"), 2, PayerNameMaxLength, "Nome do pagador");
        var document = Guard.NotNullOrWhiteSpace(payerDocument, "Documento do pagador");

        if (document.Length is not (11 or 14) || !document.All(char.IsAsciiDigit))
            throw new DomainException("O documento do pagador deve ser um CPF (11 dígitos) ou CNPJ (14 dígitos), sem pontuação.");

        if (maxAmount.Amount <= 0)
            throw new DomainException("O valor máximo autorizado deve ser positivo.");

        return new Mandate(MandateId.New(), tenantId, subscriptionId, customerId, name, document, maxAmount, now);
    }

    public bool CanCharge(Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);

        return Status == MandateStatus.Active
            && amount.Currency == MaxAmount.Currency
            && amount.Amount <= MaxAmount.Amount;
    }

    public void MarkSubmitted(DateTimeOffset now)
    {
        if (Status != MandateStatus.Pending)
            return;

        Status = MandateStatus.AwaitingApproval;
        SubmittedAt = now;
        PspAttempts = 0;
        LastError = null;
        NextPspAttemptAt = null;
    }

    public void RegisterPspFailure(string error, bool permanent, DateTimeOffset now)
    {
        if (Status != MandateStatus.Pending)
            return;

        ArgumentNullException.ThrowIfNull(error);

        LastError = error.Length <= 500 ? error : error[..500];
        PspAttempts++;
        NextPspAttemptAt = now + TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, PspAttempts)));

        if (permanent || PspAttempts >= MaxPspAttempts)
            End(MandateStatus.Rejected, $"psp_error: {LastError}", now);
    }

    public void Approve(DateTimeOffset now)
    {
        // Pending também: o webhook pode chegar antes de gravarmos a resposta do envio.
        if (Status is not (MandateStatus.Pending or MandateStatus.AwaitingApproval))
            return;

        Status = MandateStatus.Active;
        ActivatedAt = now;
        Raise(new MandateActivated(Id, now));
    }

    public void Reject(string reason, DateTimeOffset now)
    {
        if (Status is MandateStatus.Pending or MandateStatus.AwaitingApproval)
            End(MandateStatus.Rejected, reason, now);
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status is MandateStatus.Pending or MandateStatus.AwaitingApproval or MandateStatus.Active)
            End(MandateStatus.Canceled, reason, now);
    }

    private void End(MandateStatus status, string reason, DateTimeOffset now)
    {
        Status = status;
        EndReason = reason;
        EndedAt = now;
        Raise(new MandateEnded(Id, status, reason, now));
    }
}